using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Abp.Application.Services;
using Abp.Authorization;
using Abp.Domain.Repositories;
using Abp.Runtime.Session;
using Abp.Timing;
using Microsoft.EntityFrameworkCore;

namespace TOEIC.Exams;

[AbpAuthorize]
public class StudentExamAppService : TOEICAppServiceBase
{
    private const int DurationMinutes = 75;
    private readonly IRepository<Exam> _exams;
    private readonly IRepository<Question> _questions;
    private readonly IRepository<Attempt> _attempts;
    private readonly IRepository<AttemptQuestion> _attemptQuestions;

    public StudentExamAppService(IRepository<Exam> exams, IRepository<Question> questions,
        IRepository<Attempt> attempts, IRepository<AttemptQuestion> attemptQuestions)
    { _exams = exams; _questions = questions; _attempts = attempts; _attemptQuestions = attemptQuestions; }

    public async Task<List<StudentExamDto>> GetPublishedExams()
    {
        return await _exams.GetAll().Where(e => e.Status == ExamStatus.Published)
            .Select(e => new StudentExamDto { Id = e.Id, Title = e.Title, QuestionCount = e.Questions.Count, DurationMinutes = DurationMinutes }).ToListAsync();
    }

    public async Task<StudentAttemptDto> Start(int examId)
    {
        var userId = AbpSession.GetUserId();
        var now = Clock.Now;
        var existing = await _attempts.GetAll().Where(a => a.UserId == userId && a.ExamId == examId && a.SubmittedAt == null).FirstOrDefaultAsync();
        if (existing != null)
        {
            if (now >= existing.DeadlineAt) return await SubmitInternal(existing, now);
            return await GetAttempt(existing.Id);
        }
        var exam = await _exams.GetAll().Where(e => e.Id == examId && e.Status == ExamStatus.Published).FirstOrDefaultAsync();
        if (exam == null) throw new Abp.UI.UserFriendlyException("Không tìm thấy đề thi đã xuất bản.");
        var qs = await _questions.GetAll().Where(q => q.ExamId == examId).Include(q => q.Options).OrderBy(q => q.QuestionNumber).ToListAsync();
        if (qs.Count == 0) throw new Abp.UI.UserFriendlyException("Đề thi chưa có câu hỏi.");
        var attempt = new Attempt { UserId = userId, ExamId = examId, StartedAt = now, DeadlineAt = now.AddMinutes(DurationMinutes) };
        await _attempts.InsertAsync(attempt);
        await CurrentUnitOfWork.SaveChangesAsync();
        var order = qs.ToList();
        if (exam.ShuffleQuestions) order = order.OrderBy(_ => Guid.NewGuid()).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            var options = order[i].Options.ToList();
            if (exam.ShuffleOptions || order[i].ShuffleOptions) options = options.OrderBy(_ => Guid.NewGuid()).ToList();
            await _attemptQuestions.InsertAsync(new AttemptQuestion { AttemptId = attempt.Id, QuestionId = order[i].Id, SortOrder = i + 1, DisplayOrder = System.Text.Json.JsonSerializer.Serialize(options.Select(o => o.Id)) });
        }
        await CurrentUnitOfWork.SaveChangesAsync();
        return await GetAttempt(attempt.Id);
    }

    public async Task<StudentAttemptDto> GetAttempt(int attemptId)
    {
        var a = await Owned(attemptId);
        if (a.SubmittedAt == null && Clock.Now >= a.DeadlineAt) return await SubmitInternal(a, Clock.Now);
        var rows = await _attemptQuestions.GetAll().Where(x => x.AttemptId == a.Id)
            .Include(x => x.Question).ThenInclude(q => q.Options).Include(x => x.Question).ThenInclude(q => q.Group).ThenInclude(g => g.Passages)
            .OrderBy(x => x.SortOrder).ToListAsync();
        return new StudentAttemptDto { Id = a.Id, ExamId = a.ExamId, DeadlineAt = ToUtc(a.DeadlineAt), ServerNow = ToUtc(Clock.Now), Submitted = a.SubmittedAt != null,
            Questions = rows.Select(x => new StudentQuestionDto { AttemptQuestionId = x.Id, Number = x.Question.QuestionNumber,
                Part = x.Question.Group == null ? 5 : x.Question.Group.Part, Text = x.Question.Text,
                Passages = x.Question.Group?.Passages.OrderBy(p => p.SortOrder).Select(p => new StudentPassageDto { Content = p.Content, ImagePath = p.ImagePath }).ToList() ?? new List<StudentPassageDto>(),
                Options = OrderedOptions(x), SelectedOptionId = x.SelectedOptionId }).ToList(),
            CorrectCount = a.SubmittedAt == null ? null : a.CorrectCount, WrongCount = a.SubmittedAt == null ? null : a.WrongCount, SkippedCount = a.SubmittedAt == null ? null : a.SkippedCount };
    }

    // Tham số gói trong DTO: ABP đọc kiểu phức tạp từ JSON body (kiểu int đơn lẻ chỉ đọc từ query string)
    public async Task SaveAnswer(SaveAnswerInput input)
    {
        var (attemptQuestionId, optionId) = (input.AttemptQuestionId, input.OptionId);
        var row = await _attemptQuestions.GetAll().Include(x => x.Attempt).Include(x => x.Question).Include(x => x.Question.Options).FirstOrDefaultAsync(x => x.Id == attemptQuestionId);
        if (row == null || row.Attempt.UserId != AbpSession.GetUserId()) throw new Abp.UI.UserFriendlyException("Không tìm thấy câu hỏi trong bài thi.");
        if (row.Attempt.SubmittedAt != null || Clock.Now >= row.Attempt.DeadlineAt) throw new Abp.UI.UserFriendlyException("Bài thi đã hết giờ hoặc đã nộp.");
        if (optionId.HasValue && !row.Question.Options.Any(o => o.Id == optionId.Value)) throw new Abp.UI.UserFriendlyException("Lựa chọn không hợp lệ.");
        row.SelectedOptionId = optionId;
        await _attemptQuestions.UpdateAsync(row);
    }

    public async Task<StudentAttemptDto> Submit(SubmitInput input)
    {
        var a = await Owned(input.AttemptId);
        return a.SubmittedAt == null ? await SubmitInternal(a, Clock.Now) : await GetAttempt(a.Id);
    }

    private async Task<StudentAttemptDto> SubmitInternal(Attempt a, DateTime now)
    {
        if (a.SubmittedAt != null) return await GetAttempt(a.Id);
        var rows = await _attemptQuestions.GetAll().Where(x => x.AttemptId == a.Id).Include(x => x.Question).ThenInclude(q => q.Options).ToListAsync();
        a.CorrectCount = rows.Count(x => x.SelectedOptionId.HasValue && x.Question.Options.Any(o => o.Id == x.SelectedOptionId && o.IsCorrect));
        a.SkippedCount = rows.Count(x => !x.SelectedOptionId.HasValue);
        a.WrongCount = rows.Count - a.CorrectCount - a.SkippedCount;
        a.SubmittedAt = now > a.DeadlineAt ? a.DeadlineAt : now;
        await _attempts.UpdateAsync(a);
        await CurrentUnitOfWork.SaveChangesAsync();
        return await GetAttempt(a.Id);
    }

    /// <summary>Giờ lưu trong DB là giờ địa phương của server (Clock mặc định); trả về UTC để JSON có hậu tố Z.</summary>
    private static DateTime ToUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime();

    private async Task<Attempt> Owned(int id)
    {
        var a = await _attempts.GetAll().FirstOrDefaultAsync(x => x.Id == id && x.UserId == AbpSession.GetUserId());
        return a ?? throw new Abp.UI.UserFriendlyException("Không tìm thấy bài thi.");
    }

    private static List<StudentOptionDto> OrderedOptions(AttemptQuestion row)
    {
        var ids = System.Text.Json.JsonSerializer.Deserialize<List<int>>(row.DisplayOrder ?? "[]") ?? new List<int>();
        return ids.Select((id, i) => row.Question.Options.FirstOrDefault(o => o.Id == id) is { } o ? new StudentOptionDto { Id = o.Id, Label = ((char)('A' + i)).ToString(), Text = o.Text } : null).Where(o => o != null).ToList();
    }
}

public class SaveAnswerInput { public int AttemptQuestionId { get; set; } public int? OptionId { get; set; } }
public class SubmitInput { public int AttemptId { get; set; } }
public class StudentExamDto { public int Id { get; set; } public string Title { get; set; } public int QuestionCount { get; set; } public int DurationMinutes { get; set; } }
public class StudentAttemptDto { public int Id { get; set; } public int ExamId { get; set; } public DateTime DeadlineAt { get; set; } public DateTime ServerNow { get; set; } public bool Submitted { get; set; } public int? CorrectCount { get; set; } public int? WrongCount { get; set; } public int? SkippedCount { get; set; } public List<StudentQuestionDto> Questions { get; set; } }
public class StudentQuestionDto { public int AttemptQuestionId { get; set; } public int Number { get; set; } public int Part { get; set; } public string Text { get; set; } public List<StudentPassageDto> Passages { get; set; } public List<StudentOptionDto> Options { get; set; } public int? SelectedOptionId { get; set; } }
public class StudentPassageDto { public string Content { get; set; } public string ImagePath { get; set; } }
public class StudentOptionDto { public int Id { get; set; } public string Label { get; set; } public string Text { get; set; } }
