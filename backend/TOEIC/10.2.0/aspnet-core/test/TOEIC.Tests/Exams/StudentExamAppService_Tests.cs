using System;
using System.Linq;
using System.Threading.Tasks;
using Abp.Domain.Uow;
using Abp.UI;
using Shouldly;
using TOEIC.Exams;
using Xunit;

namespace TOEIC.Tests.Exams;

public class StudentExamAppService_Tests : TOEICTestBase
{
    private readonly StudentExamAppService _service;

    public StudentExamAppService_Tests()
    {
        _service = Resolve<StudentExamAppService>();
    }

    /// <summary>Gọi service trong một unit of work, như khi đi qua HTTP (method không virtual nên interceptor UoW không bọc khi gọi thẳng).</summary>
    private async Task<T> Uow<T>(Func<Task<T>> action)
    {
        using var uow = Resolve<IUnitOfWorkManager>().Begin();
        var result = await action();
        await uow.CompleteAsync();
        return result;
    }

    private Task Uow(Func<Task> action) => Uow(async () => { await action(); return 0; });

    /// <summary>Đề đã xuất bản có 1 câu, đáp án đúng là A.</summary>
    private int SeedPublishedExam() => UsingDbContext(db =>
    {
        var exam = new Exam { Title = "Đề test", Status = ExamStatus.Published, CreatedAt = DateTime.Now, PublishedAt = DateTime.Now };
        exam.Questions.Add(new Question
        {
            QuestionNumber = 101,
            Text = "Q101",
            Options =
            {
                new Option { Label = "A", Text = "a", IsCorrect = true },
                new Option { Label = "B", Text = "b" },
            },
        });
        db.Exams.Add(exam);
        db.SaveChanges();
        return exam.Id;
    });

    [Fact]
    public async Task SaveAnswer_After_Submit_Throws_Exam_Closed()
    {
        var examId = SeedPublishedExam();
        var attempt = await Uow(() => _service.Start(examId));
        await Uow(() => _service.Submit(new SubmitInput { AttemptId = attempt.Id }));

        var ex = await Should.ThrowAsync<UserFriendlyException>(() =>
            Uow(() => _service.SaveAnswer(new SaveAnswerInput { AttemptQuestionId = attempt.Questions[0].AttemptQuestionId, OptionId = attempt.Questions[0].Options[0].Id })));

        ex.Message.ShouldBe("Bài thi đã hết giờ hoặc đã nộp.");
    }

    [Fact]
    public async Task Submit_Already_Submitted_Returns_Same_Result_Without_Error()
    {
        var examId = SeedPublishedExam();
        var attempt = await Uow(() => _service.Start(examId));
        var q = attempt.Questions[0];
        await Uow(() => _service.SaveAnswer(new SaveAnswerInput { AttemptQuestionId = q.AttemptQuestionId, OptionId = q.Options.Single(o => o.Text == "a").Id }));
        var first = await Uow(() => _service.Submit(new SubmitInput { AttemptId = attempt.Id }));

        var second = await Uow(() => _service.Submit(new SubmitInput { AttemptId = attempt.Id }));

        second.Submitted.ShouldBeTrue();
        (second.CorrectCount, second.WrongCount, second.SkippedCount).ShouldBe((1, 0, 0));
        (second.CorrectCount, second.WrongCount, second.SkippedCount).ShouldBe((first.CorrectCount, first.WrongCount, first.SkippedCount));
        UsingDbContext(db => db.Attempts.Count().ShouldBe(1));
    }

    [Fact]
    public async Task Submit_Unknown_Attempt_Throws_Not_Found()
    {
        var ex = await Should.ThrowAsync<UserFriendlyException>(() => Uow(() => _service.Submit(new SubmitInput { AttemptId = 999999 })));

        ex.Message.ShouldBe("Không tìm thấy bài thi.");
    }
}
