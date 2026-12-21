using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Shouldly;
using TOEIC.Exams;
using Xunit;

namespace TOEIC.Tests.Exams;

public class ExamImporter_Tests : TOEICTestBase
{
    private const string P = "[" + ExamImporter.StudentId + "_";

    private readonly ExamImporter _importer;

    public ExamImporter_Tests()
    {
        _importer = Resolve<ExamImporter>();
    }

    [Fact]
    public async Task Valid_File_Saves_100_Questions()
    {
        var result = await _importer.ImportAsync(Docx(ValidExam()));

        result.Errors.ShouldBeEmpty();
        result.ExamId.ShouldNotBeNull();
        UsingDbContext(db =>
        {
            var exam = db.Exams.Single();
            exam.Title.ShouldBe("Đề mẫu");
            exam.Status.ShouldBe(ExamStatus.Draft);
            exam.ShuffleQuestions.ShouldBeTrue();
            db.Questions.Count().ShouldBe(100);
            db.Questions.Count(q => q.GroupId == null).ShouldBe(30);
            db.Options.Count().ShouldBe(400);
            db.Options.Count(o => o.IsCorrect).ShouldBe(100);
            db.QuestionGroups.Count().ShouldBe(4 + 18);
            db.Passages.Count().ShouldBe(4 + 18 + 1);
            db.Questions.Single(q => q.QuestionNumber == 101).Text.ShouldBe("Q101 text\nQ101 line 2");
            db.Questions.Single(q => q.QuestionNumber == 105).ShuffleOptions.ShouldBeTrue();
            db.Questions.Single(q => q.QuestionNumber == 106).ShuffleOptions.ShouldBeFalse();
        });
    }

    [Fact]
    public async Task Tagged_Reading_Test10_File_Imports_100_Questions()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        FileInfo source = null;
        while (directory != null && source == null)
        {
            var candidate = new FileInfo(Path.Combine(directory.FullName, "2380612690_TOEIC_Reading_Test10.docx"));
            if (candidate.Exists) source = candidate;
            directory = directory.Parent;
        }

        source.ShouldNotBeNull("The tagged exam document should be available at the workspace root.");
        await using var stream = source.OpenRead();
        var result = await _importer.ImportAsync(stream);

        result.Errors.ShouldBeEmpty();
        result.ExamId.ShouldNotBeNull();
        UsingDbContext(db =>
        {
            db.Questions.Count().ShouldBe(100);
            db.Exams.Single().Title.ShouldBe("ETS TOEIC READING TEST 10");
        });
    }

    [Fact]
    public async Task File_With_Errors_Saves_Nothing_And_Lists_Errors()
    {
        var lines = ValidExam().Select(l => l.Replace("Q162 ", "Q154 ")).ToList(); // câu 162 trùng câu 154
        lines.Remove(P + "D] Q118 option D");
        lines.RemoveAt(lines.FindIndex(lines.IndexOf(P + "QUESTION] 134"), l => l.StartsWith(P + "ANSWER]")));
        var q147 = lines.IndexOf(P + "QUESTION] 147");
        lines.RemoveRange(q147, lines.IndexOf(P + "QUESTION] 148") - q147);

        var result = await _importer.ImportAsync(Docx(lines));

        result.ExamId.ShouldBeNull();
        int LineOf(int no) => lines.IndexOf(P + "QUESTION] " + no) + 1;
        result.Errors.ShouldBe(new[]
        {
            new ExamImportError(0, null, "Sai số lượng câu", "Đề có 99 câu, cần đúng 100 câu (101–200)."),
            new ExamImportError(LineOf(118), 118, "Thiếu đáp án", "Câu 118 chỉ có 3 phương án (A, B, C), thiếu phương án D."),
            new ExamImportError(LineOf(134), 134, "Chưa đánh dấu đúng", "Câu 134 chưa được đánh dấu đáp án đúng bằng [2380612690_ANSWER]."),
            new ExamImportError(LineOf(148), 148, "Sai số thứ tự", "Phát hiện câu 148 đứng ngay sau câu 146 (bị thiếu câu 147)."),
            new ExamImportError(LineOf(162), 162, "Câu trùng lặp", "Nội dung câu 162 trùng lặp với câu 154 trong cùng đề thi."),
        });
        UsingDbContext(db => db.Exams.Count().ShouldBe(0));
    }

    [Fact]
    public async Task Not_A_Docx_Returns_Error()
    {
        var result = await _importer.ImportAsync(new MemoryStream(new byte[] { 1, 2, 3 }));

        result.ExamId.ShouldBeNull();
        result.Errors.Single().Type.ShouldBe("File không hợp lệ");
    }

    [Fact]
    public async Task Corrupt_Docx_Xml_Returns_Error()
    {
        var stream = Docx(ValidExam());
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.GetEntry("word/document.xml");
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
            writer.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p>");
        }

        stream.Position = 0;
        var result = await _importer.ImportAsync(stream);

        result.ExamId.ShouldBeNull();
        result.Errors.Single().Type.ShouldBe("File không hợp lệ");
    }

    [Fact]
    public void Soft_Line_Break_And_Lowercase_Tag_Are_Read_As_Tags()
    {
        var lines = ValidExam();
        lines[lines.IndexOf(P + "HINT] Q101 hint")] = "[2380612690_hint] Q101 hint";
        var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var paragraphs = lines.Select(t => new Paragraph(new Run(new Text(t) { Space = SpaceProcessingModeValues.Preserve }))).ToList();
            // Câu 101: phương án A và B trong cùng một đoạn, ngăn bởi Shift+Enter
            var a101 = paragraphs.First(p => p.InnerText == P + "A] Q101 option A");
            a101.AppendChild(new Run(new Break(), new Text(P + "B] Q101 option B")));
            paragraphs.Remove(paragraphs.First(p => p.InnerText == P + "B] Q101 option B"));
            doc.AddMainDocumentPart().Document = new Document(new Body(paragraphs));
        }

        stream.Position = 0;
        var (exam, errors) = ExamImporter.Parse(stream);

        errors.ShouldBeEmpty();
        var q101 = exam.Questions.Single(q => q.QuestionNumber == 101);
        q101.Options.Single(o => o.Label == "A").Text.ShouldBe("Q101 option A");
        q101.Options.Single(o => o.Label == "B").Text.ShouldBe("Q101 option B");
        q101.Hint.ShouldBe("Q101 hint");
    }

    /// <summary>Đề hợp lệ tối thiểu: Part 5 (101–130), Part 6 (131–146, 4 đoạn), Part 7 (147–200, 18 đoạn, đoạn đầu là đoạn kép).</summary>
    private static List<string> ValidExam()
    {
        var lines = new List<string> { P + "TITLE] Đề mẫu", P + "SHUFFLE_QUESTIONS]", P + "PART] 5" };
        for (var n = 101; n <= 130; n++)
        {
            AddQuestion(lines, n, $"Q{n} text");
        }

        lines.Add(P + "PART] 6");
        for (var n = 131; n <= 146; n++)
        {
            if ((n - 131) % 4 == 0)
            {
                lines.Add(P + $"PASSAGE] Passage for {n}: blank [{n}] ...");
            }

            AddQuestion(lines, n, null);
        }

        lines.Add(P + "PART] 7");
        for (var n = 147; n <= 200; n++)
        {
            if ((n - 147) % 3 == 0)
            {
                lines.Add(P + $"PASSAGE] Memo for {n}");
                lines.Add("Second paragraph of memo");
                if (n == 147)
                {
                    lines.Add(P + "PASSAGE] Email for 147");
                }
            }

            AddQuestion(lines, n, $"Q{n} text");
        }

        return lines;
    }

    private static void AddQuestion(List<string> lines, int n, string text)
    {
        lines.Add(P + "QUESTION] " + n);
        if (text != null)
        {
            lines.Add(text);
        }

        if (n == 101)
        {
            lines.Add("Q101 line 2");
        }

        if (n == 105)
        {
            lines.Add(P + "SHUFFLE_OPTIONS]");
        }

        foreach (var label in new[] { "A", "B", "C", "D" })
        {
            lines.Add(P + $"{label}] Q{n} option {label}");
        }

        lines.Add(P + "ANSWER] B");
        lines.Add(P + $"HINT] Q{n} hint");
    }

    private static MemoryStream Docx(IEnumerable<string> paragraphs)
    {
        var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            doc.AddMainDocumentPart().Document = new Document(new Body(
                paragraphs.Select(t => new Paragraph(new Run(new Text(t) { Space = SpaceProcessingModeValues.Preserve })))));
        }

        stream.Position = 0;
        return stream;
    }
}
