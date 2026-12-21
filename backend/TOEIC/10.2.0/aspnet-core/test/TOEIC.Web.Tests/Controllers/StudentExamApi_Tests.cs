using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Shouldly;
using TOEIC.Exams;
using TOEIC.Models.TokenAuth;
using Xunit;

namespace TOEIC.Web.Tests.Controllers;

/// <summary>Gọi API sinh viên qua pipeline ABP thật (TestServer: routing, JWT, filter bọc lỗi, model binding).</summary>
public class StudentExamApi_Tests : TOEICWebTestBase
{
    private const string Api = "/api/services/app/StudentExam/";

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string path, string json)
    {
        var response = await Client.PostAsync(Api + path, new StringContent(json, Encoding.UTF8, "application/json"));
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
    }

    private static string Message(JsonElement body) => body.GetProperty("error").GetProperty("message").GetString();

    /// <summary>Đăng nhập admin của DB test (seed), tạo đề 1 câu đã xuất bản (A đúng), bắt đầu làm bài.</summary>
    private async Task<JsonElement> LoginAndStartAsync()
    {
        await AuthenticateAsync(null, new AuthenticateModel { UserNameOrEmailAddress = "admin", Password = "123qwe" });
        var examId = UsingDbContext(db =>
        {
            var exam = new Exam { Title = "Đề test", Status = ExamStatus.Published, CreatedAt = DateTime.Now, PublishedAt = DateTime.Now };
            exam.Questions.Add(new Question
            {
                QuestionNumber = 101,
                Text = "Q101",
                Options = { new Option { Label = "A", Text = "a", IsCorrect = true }, new Option { Label = "B", Text = "b" } },
            });
            db.Exams.Add(exam);
            db.SaveChanges();
            return exam.Id;
        });
        var (status, body) = await PostAsync($"Start?examId={examId}", "{}");
        status.ShouldBe(HttpStatusCode.OK);
        return body.GetProperty("result");
    }

    [Fact]
    public async Task Start_Returns_Utc_Times_With_Z_Suffix()
    {
        var attempt = await LoginAndStartAsync();

        attempt.GetProperty("deadlineAt").GetString().ShouldEndWith("Z");
        attempt.GetProperty("serverNow").GetString().ShouldEndWith("Z");
        var deadline = DateTime.Parse(attempt.GetProperty("deadlineAt").GetString()).ToUniversalTime();
        var now = DateTime.Parse(attempt.GetProperty("serverNow").GetString()).ToUniversalTime();
        (deadline - now).TotalMinutes.ShouldBeInRange(74.9, 75.1);
    }

    [Fact]
    public async Task SaveAnswer_And_Submit_Read_Json_Body()
    {
        var attempt = await LoginAndStartAsync();
        var question = attempt.GetProperty("questions")[0];
        var optionA = question.GetProperty("options").EnumerateArray().Single(o => o.GetProperty("text").GetString() == "a");

        var save = await PostAsync("SaveAnswer",
            $"{{\"attemptQuestionId\":{question.GetProperty("attemptQuestionId").GetInt32()},\"optionId\":{optionA.GetProperty("id").GetInt32()}}}");
        save.Status.ShouldBe(HttpStatusCode.OK);

        var submit = await PostAsync("Submit", $"{{\"attemptId\":{attempt.GetProperty("id").GetInt32()}}}");
        submit.Status.ShouldBe(HttpStatusCode.OK);
        var result = submit.Body.GetProperty("result");
        result.GetProperty("submitted").GetBoolean().ShouldBeTrue();
        result.GetProperty("correctCount").GetInt32().ShouldBe(1);
        result.GetProperty("deadlineAt").GetString().ShouldEndWith("Z"); // đọc lại từ DB vẫn là UTC

        var again = await PostAsync("Submit", $"{{\"attemptId\":{attempt.GetProperty("id").GetInt32()}}}");
        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Body.GetProperty("result").GetProperty("correctCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Business_Errors_Return_400_With_Message()
    {
        var attempt = await LoginAndStartAsync();
        var question = attempt.GetProperty("questions")[0];
        await PostAsync("Submit", $"{{\"attemptId\":{attempt.GetProperty("id").GetInt32()}}}");

        var save = await PostAsync("SaveAnswer",
            $"{{\"attemptQuestionId\":{question.GetProperty("attemptQuestionId").GetInt32()},\"optionId\":null}}");
        save.Status.ShouldBe(HttpStatusCode.BadRequest);
        Message(save.Body).ShouldBe("Bài thi đã hết giờ hoặc đã nộp.");

        var unknown = await PostAsync("Submit", "{\"attemptId\":999999}");
        unknown.Status.ShouldBe(HttpStatusCode.BadRequest);
        Message(unknown.Body).ShouldBe("Không tìm thấy bài thi.");
    }
}
