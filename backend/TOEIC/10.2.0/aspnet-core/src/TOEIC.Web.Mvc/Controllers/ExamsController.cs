using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Abp.AspNetCore.Mvc.Authorization;
using Abp.Domain.Repositories;
using Abp.Linq.Extensions;
using Abp.Timing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TOEIC.Authorization;
using TOEIC.Controllers;
using TOEIC.Exams;
using TOEIC.Web.Models.Exams;

namespace TOEIC.Web.Controllers;

/// <summary>Cổng giảng viên: danh sách đề, import, xem trước, sửa câu, xuất bản, thống kê.</summary>
[AbpMvcAuthorize(PermissionNames.Pages_Exams)]
public class ExamsController : TOEICControllerBase
{
    private const long MaxUploadBytes = 10 * 1024 * 1024;
    private static readonly string[] Labels = { "A", "B", "C", "D" };

    private readonly IRepository<Exam> _examRepository;
    private readonly IRepository<Question> _questionRepository;
    private readonly IRepository<Attempt> _attemptRepository;
    private readonly IRepository<AttemptQuestion> _attemptQuestionRepository;
    private readonly ExamImporter _examImporter;

    public ExamsController(
        IRepository<Exam> examRepository,
        IRepository<Question> questionRepository,
        IRepository<Attempt> attemptRepository,
        IRepository<AttemptQuestion> attemptQuestionRepository,
        ExamImporter examImporter)
    {
        _examRepository = examRepository;
        _questionRepository = questionRepository;
        _attemptRepository = attemptRepository;
        _attemptQuestionRepository = attemptQuestionRepository;
        _examImporter = examImporter;
    }

    public async Task<ActionResult> Index(string q)
    {
        ViewBag.Query = q;
        var exams = await _examRepository.GetAll()
            .WhereIf(!string.IsNullOrWhiteSpace(q), e => e.Title.Contains(q))
            .OrderByDescending(e => e.CreatedAt)
            .Select(e => new ExamListItem(e.Id, e.Title, e.Status, e.Questions.Count))
            .ToListAsync();
        return View(exams);
    }

    public ActionResult Import()
    {
        return View((ExamImportResult)null);
    }

    [HttpPost]
    [RequestSizeLimit(MaxUploadBytes + 1024 * 1024)] // chừa chỗ cho phần đầu multipart
    public async Task<ActionResult> Import(IFormFile file)
    {
        ViewBag.FileName = file?.FileName;
        string error = null;
        if (file == null || file.Length == 0)
        {
            error = "Chưa chọn file.";
        }
        else if (!string.Equals(Path.GetExtension(file.FileName), ".docx", StringComparison.OrdinalIgnoreCase))
        {
            error = "Chỉ hỗ trợ file Word .docx.";
        }
        else if (file.Length > MaxUploadBytes)
        {
            error = "File vượt quá 10 MB.";
        }

        if (error != null)
        {
            return View(new ExamImportResult { Errors = { new ExamImportError(0, null, "File không hợp lệ", error) } });
        }

        await using var stream = file.OpenReadStream();
        return View(await _examImporter.ImportAsync(stream));
    }

    public async Task<ActionResult> Preview(int id, int? q)
    {
        var exam = await _examRepository.GetAll()
            .Include(e => e.Groups).ThenInclude(g => g.Passages)
            .Include(e => e.Questions).ThenInclude(x => x.Options)
            .AsSplitQuery()
            .FirstOrDefaultAsync(e => e.Id == id);
        if (exam == null || exam.Questions.Count == 0)
        {
            return NotFound();
        }

        var selected = exam.Questions.FirstOrDefault(x => x.QuestionNumber == q)
                       ?? exam.Questions.OrderBy(x => x.QuestionNumber).First();
        return View(new ExamPreviewViewModel(exam, selected));
    }

    public async Task<ActionResult> Edit(int id, int no = 101)
    {
        var question = await FindQuestionAsync(id, no);
        return question == null ? NotFound() : View(question);
    }

    [HttpPost]
    public async Task<ActionResult> Edit(int id, int no, string text, string[] options, string correct, string hint,
        bool shuffleQuestions, bool shuffleOptions)
    {
        var question = await FindQuestionAsync(id, no);
        if (question == null)
        {
            return NotFound();
        }

        var error = ValidateEdit(question, text, options, correct);
        if (error != null)
        {
            TempData["Error"] = error;
            return RedirectToAction(nameof(Edit), new { id, no });
        }

        question.Text = text?.Trim() ?? "";
        question.Hint = string.IsNullOrWhiteSpace(hint) ? null : hint.Trim();
        question.ShuffleOptions = shuffleOptions;
        question.Exam.ShuffleQuestions = shuffleQuestions;
        for (var i = 0; i < Labels.Length; i++)
        {
            var option = question.Options.Single(o => o.Label == Labels[i]);
            option.Text = options[i].Trim();
            option.IsCorrect = Labels[i] == correct;
        }

        TempData["Success"] = $"Đã lưu câu {no}.";
        return RedirectToAction(nameof(Edit), new { id, no });
    }

    [HttpPost]
    public async Task<ActionResult> Publish(int id)
    {
        var exam = await _examRepository.FirstOrDefaultAsync(id);
        if (exam == null)
        {
            return NotFound();
        }

        if (exam.Status == ExamStatus.Draft)
        {
            exam.Status = ExamStatus.Published;
            exam.PublishedAt = Clock.Now;
        }

        return RedirectToAction(nameof(Index));
    }

    public async Task<ActionResult> Stats()
    {
        var submitted = _attemptRepository.GetAll().Where(a => a.SubmittedAt != null);
        var attemptCount = await submitted.CountAsync();
        var averageCorrect = attemptCount == 0 ? 0 : await submitted.AverageAsync(a => (double)a.CorrectCount);

        var perExam = (await _examRepository.GetAll()
                .Where(e => e.Status == ExamStatus.Published)
                .Select(e => new { e.Title, Attempts = submitted.Count(a => a.ExamId == e.Id) })
                .OrderByDescending(x => x.Attempts)
                .ToListAsync())
            .Select(x => new ExamAttemptStat(x.Title, x.Attempts))
            .ToList();

        // "Sai" = đã chọn đáp án nhưng chọn sai; câu bỏ qua không tính là sai
        var top = await _attemptQuestionRepository.GetAll()
            .Where(aq => aq.Attempt.SubmittedAt != null)
            .Select(aq => new { aq.QuestionId, Wrong = aq.SelectedOptionId != null && !aq.SelectedOption.IsCorrect })
            .GroupBy(x => x.QuestionId)
            .Select(g => new { QuestionId = g.Key, Total = g.Count(), Wrong = g.Count(x => x.Wrong) })
            .Where(x => x.Wrong > 0)
            .OrderByDescending(x => x.Wrong)
            .Take(10)
            .ToListAsync();

        var ids = top.Select(x => x.QuestionId).ToList();
        var questions = await _questionRepository.GetAll()
            .Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.QuestionNumber, x.Exam.Title, Part = x.Group == null ? 5 : x.Group.Part })
            .ToDictionaryAsync(x => x.Id);

        var topWrong = top
            .Select(x => new WrongQuestionStat(
                questions[x.QuestionId].QuestionNumber,
                questions[x.QuestionId].Title,
                questions[x.QuestionId].Part,
                (int)Math.Round(100.0 * x.Wrong / x.Total)))
            .ToList();

        var publishedCount = await _examRepository.CountAsync(e => e.Status == ExamStatus.Published);
        return View(new ExamStatsViewModel(attemptCount, averageCorrect, publishedCount, perExam, topWrong));
    }

    private static string ValidateEdit(Question question, string text, string[] options, string correct)
    {
        if (question.Exam.Status == ExamStatus.Published)
        {
            return "Đề đã xuất bản, không được sửa nội dung.";
        }

        if (options is not { Length: 4 } || options.Any(string.IsNullOrWhiteSpace))
        {
            return "Cần nhập đủ 4 phương án A, B, C, D.";
        }

        if (!Labels.Contains(correct))
        {
            return "Chưa chọn đáp án đúng.";
        }

        // Part 6: chỗ trống nằm trong đoạn văn nên câu hỏi được để trống
        if (question.Group?.Part != 6 && string.IsNullOrWhiteSpace(text))
        {
            return "Nội dung câu hỏi không được để trống.";
        }

        return null;
    }

    private Task<Question> FindQuestionAsync(int examId, int number)
    {
        return _questionRepository.GetAll()
            .Include(x => x.Exam)
            .Include(x => x.Group)
            .Include(x => x.Options)
            .FirstOrDefaultAsync(x => x.ExamId == examId && x.QuestionNumber == number);
    }
}
