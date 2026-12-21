using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Threading.Tasks;
using Abp.Dependency;
using Abp.Domain.Repositories;
using Abp.Domain.Uow;
using Abp.Timing;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace TOEIC.Exams;

/// <summary>Một lỗi import. Line: số đoạn văn trong file Word (0 = cả file), dùng để sắp xếp; Question: số câu liên quan (null = cả file).</summary>
public record ExamImportError(int Line, int? Question, string Type, string Message);

public class ExamImportResult
{
    public int? ExamId { get; set; }
    public List<ExamImportError> Errors { get; set; } = new();
}

/// <summary>
/// Đọc đề TOEIC Reading từ .docx. Mỗi tag nằm đầu một đoạn văn, dạng [2380612690_TÊN_TAG] nội dung.
/// Đoạn không có tag được nối vào tag ngay trước (nội dung bài đọc, câu hỏi, phương án, gợi ý nhiều dòng).
/// Tag: TITLE, SHUFFLE_QUESTIONS, SHUFFLE_OPTIONS, PART, PASSAGE, QUESTION, A, B, C, D, ANSWER, HINT.
/// SHUFFLE_OPTIONS đặt trước PART đầu tiên áp dụng cho cả đề; đặt trong khối câu hỏi chỉ áp dụng cho câu đó.
/// </summary>
public class ExamImporter : ITransientDependency
{
    public const string StudentId = "2380612690";
    public const int TotalQuestions = 100;

    private static readonly Regex TagRegex = new(@"^\[(\d+)_([A-Z_]+)\]\s*(.*)$", RegexOptions.IgnoreCase);
    private static readonly string[] Labels = { "A", "B", "C", "D" };

    private readonly IRepository<Exam> _examRepository;
    private readonly IUnitOfWorkManager _unitOfWorkManager;

    public ExamImporter(IRepository<Exam> examRepository, IUnitOfWorkManager unitOfWorkManager)
    {
        _examRepository = examRepository;
        _unitOfWorkManager = unitOfWorkManager;
    }

    /// <summary>Có lỗi thì không lưu gì và trả về danh sách lỗi; hợp lệ thì lưu đề (Bản nháp) trong một transaction.</summary>
    public async Task<ExamImportResult> ImportAsync(Stream docx)
    {
        var (exam, errors) = Parse(docx);
        if (errors.Count > 0)
        {
            return new ExamImportResult { Errors = errors };
        }

        using var uow = _unitOfWorkManager.Begin();
        var examId = await _examRepository.InsertAndGetIdAsync(exam);
        await uow.CompleteAsync();
        return new ExamImportResult { ExamId = examId };
    }

    public static (Exam Exam, List<ExamImportError> Errors) Parse(Stream docx)
    {
        var lines = new List<(int Line, string Text)>();
        try
        {
            // Giới hạn ký tự mỗi part để file nén "bom" không làm cạn bộ nhớ
            using var doc = WordprocessingDocument.Open(docx, false, new OpenSettings { MaxCharactersInPart = 20_000_000 });
            var paragraphs = doc.MainDocumentPart?.Document?.Body?.Descendants<Paragraph>().ToList() ?? new List<Paragraph>();
            for (var i = 0; i < paragraphs.Count; i++)
            {
                // Dòng mềm (Shift+Enter) tách thành dòng riêng, cùng số Dòng với đoạn văn chứa nó
                lines.AddRange(ParagraphText(paragraphs[i]).Split('\n').Select(t => (i + 1, t)));
            }
        }
        catch (Exception e) when (e is OpenXmlPackageException or FileFormatException or InvalidDataException or XmlException)
        {
            return (null, new List<ExamImportError> { new(0, null, "File không hợp lệ", "Không đọc được file .docx: " + e.Message) });
        }

        return Parse(NormalizeTaggedLines(lines));
    }

    private static List<(int Line, string Text)> NormalizeTaggedLines(List<(int Line, string Text)> lines)
    {
        var normalized = new List<(int Line, string Text)>();
        string questionNumber = null;
        string shuffleQuestion = null;
        string shuffleAnswer = null;
        string pendingQuestionContent = null;
        var pendingQuestionLine = 0;

        void FlushQuestionContent(string content)
        {
            normalized.Add((pendingQuestionLine, $"[{StudentId}_QUESTION] {questionNumber} {content}"));
            if (string.Equals(shuffleQuestion, "TRUE", StringComparison.OrdinalIgnoreCase))
            {
                normalized.Add((pendingQuestionLine, $"[{StudentId}_SHUFFLE_QUESTIONS]"));
            }
            if (string.Equals(shuffleAnswer, "TRUE", StringComparison.OrdinalIgnoreCase))
            {
                normalized.Add((pendingQuestionLine, $"[{StudentId}_SHUFFLE_OPTIONS]"));
            }
            questionNumber = null;
            pendingQuestionContent = null;
        }

        foreach (var (line, raw) in lines)
        {
            var text = raw.Trim();
            if (pendingQuestionContent != null)
            {
                var end = Regex.Match(text, @"^(.*?)\[/" + StudentId + @"_Q_CONTENT\]$", RegexOptions.IgnoreCase);
                pendingQuestionContent = Join(pendingQuestionContent, end.Success ? end.Groups[1].Value.Trim() : text, " ");
                if (end.Success) FlushQuestionContent(pendingQuestionContent);
                continue;
            }

            if (Regex.IsMatch(text, @"^\[/" + StudentId + @"_[A-Z0-9_]+\]$", RegexOptions.IgnoreCase))
            {
                continue;
            }

            var marker = Regex.Match(text, @"^\[" + StudentId + @"_([A-Z0-9_/]+)\](.*)$", RegexOptions.IgnoreCase);
            if (!marker.Success)
            {
                normalized.Add((line, raw));
                continue;
            }

            var tag = marker.Groups[1].Value.ToUpperInvariant();
            var body = marker.Groups[2].Value.Trim();
            var closed = Regex.Match(body, @"^(.*?)\[/" + StudentId + @"_[A-Z0-9_]+\]$", RegexOptions.IgnoreCase);
            if (closed.Success)
            {
                body = closed.Groups[1].Value.Trim();
            }

            if (tag.StartsWith('/'))
            {
                continue;
            }

            if (tag is "EXAM" or "GROUP" or "GROUP_HEADER" or "DURATION" or "TOTAL_QUESTIONS")
            {
                continue;
            }

            if (tag == "QUESTION")
            {
                if (string.IsNullOrWhiteSpace(body)) continue;
                normalized.Add((line, $"[{StudentId}_QUESTION] {body}"));
                continue;
            }

            if (tag.StartsWith("PART_") && tag.Length == 6 && tag[5] is >= '5' and <= '7')
            {
                normalized.Add((line, $"[{StudentId}_PART] {tag[5]}"));
                continue;
            }

            if (tag == "TITLE")
            {
                normalized.Add((line, $"[{StudentId}_TITLE] {body}"));
                continue;
            }

            if (tag == "PASSAGE")
            {
                normalized.Add((line, $"[{StudentId}_PASSAGE] {body}"));
                continue;
            }

            if (tag == "Q_NUM")
            {
                questionNumber = body;
                shuffleQuestion = null;
                shuffleAnswer = null;
                continue;
            }

            if (tag == "SHUFFLE_Q")
            {
                shuffleQuestion = body;
                continue;
            }

            if (tag == "SHUFFLE_A")
            {
                shuffleAnswer = body;
                continue;
            }

            if (tag == "Q_CONTENT")
            {
                pendingQuestionLine = line;
                if (closed.Success) FlushQuestionContent(body);
                else pendingQuestionContent = body;
                continue;
            }

            if (tag.Length == 5 && tag.StartsWith("OPT_") && tag[4] is 'A' or 'B' or 'C' or 'D')
            {
                body = Regex.Replace(body, @"^\([A-D]\)\s*", "", RegexOptions.IgnoreCase);
                normalized.Add((line, $"[{StudentId}_{tag[4]}] {body}"));
                continue;
            }

            if (tag is "ANSWER" or "HINT")
            {
                normalized.Add((line, $"[{StudentId}_{tag}] {body}"));
                continue;
            }

            normalized.Add((line, raw));
        }

        return normalized;
    }

    private sealed class QuestionDraft
    {
        public Question Question;
        public int Line;
        public int Part;
        public string Answer;
        public int AnswerLine;
    }

    private static string ParagraphText(Paragraph paragraph) => string.Concat(paragraph.Descendants().Select(e => e switch
    {
        Text t => t.Text,
        Break or CarriageReturn => "\n",
        TabChar => "\t",
        _ => ""
    }));

    private static (Exam, List<ExamImportError>) Parse(List<(int Line, string Text)> lines)
    {
        var errors = new List<ExamImportError>();
        var drafts = new List<QuestionDraft>();
        var exam = new Exam { Status = ExamStatus.Draft, CreatedAt = Clock.Now };

        int? part = null;
        QuestionGroup group = null;
        var groupLine = 0;
        QuestionDraft current = null;
        Action<string> append = null; // nơi nhận đoạn văn không có tag

        // Lỗi trong lúc đọc gắn với câu hỏi đang đọc
        void Error(int line, string type, string message) => errors.Add(new(line, current?.Question.QuestionNumber, type, message));

        void CheckEmptyGroup()
        {
            if (group != null && group.Questions.Count == 0)
            {
                errors.Add(new(groupLine, null, "Thiếu câu hỏi", $"Đoạn văn \"{Shorten(group.Passages.First().Content ?? "")}\" (Part {group.Part}) chưa có câu hỏi nào."));
            }
        }

        var passageLines = new List<(Passage Passage, int Line, QuestionGroup Group)>();
        foreach (var (line, raw) in lines)
        {
            var text = raw.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            var m = TagRegex.Match(text);
            if (!m.Success)
            {
                if (append == null)
                {
                    Error(line, "Thiếu tag", $"Nội dung \"{Shorten(text)}\" không thuộc tag nào.");
                }
                else
                {
                    append(text);
                }

                continue;
            }

            var tag = m.Groups[2].Value.ToUpperInvariant();
            var value = m.Groups[3].Value.Trim();
            if (m.Groups[1].Value != StudentId)
            {
                Error(line, "Sai tag", $"Tag [{m.Groups[1].Value}_{tag}] phải bắt đầu bằng mã sinh viên {StudentId}.");
                continue;
            }

            append = null;
            switch (tag)
            {
                case "TITLE":
                    exam.Title = value;
                    append = s => exam.Title = Join(exam.Title, s, " ");
                    break;

                case "SHUFFLE_QUESTIONS":
                    exam.ShuffleQuestions = true;
                    break;

                case "SHUFFLE_OPTIONS":
                    if (current != null)
                    {
                        current.Question.ShuffleOptions = true;
                    }
                    else if (part == null)
                    {
                        exam.ShuffleOptions = true;
                    }
                    else
                    {
                        Error(line, "Sai vị trí tag", $"[{StudentId}_SHUFFLE_OPTIONS] phải đặt trước Part đầu tiên hoặc trong khối câu hỏi.");
                    }

                    break;

                case "PART":
                    CheckEmptyGroup();
                    group = null;
                    current = null;
                    part = int.TryParse(value, out var p) && p is >= 5 and <= 7 ? p : null;
                    if (part == null)
                    {
                        Error(line, "Sai tag", $"[{StudentId}_PART] phải là 5, 6 hoặc 7, gặp \"{Shorten(value)}\".");
                    }

                    break;

                case "PASSAGE":
                    if (part is not (6 or 7))
                    {
                        Error(line, "Sai vị trí tag", $"[{StudentId}_PASSAGE] chỉ dùng trong Part 6 và Part 7.");
                        break;
                    }

                    // Nhiều PASSAGE liền nhau (Part 7 đoạn kép/ba) thuộc cùng một nhóm câu hỏi
                    if (group == null || group.Questions.Count > 0)
                    {
                        CheckEmptyGroup();
                        group = new QuestionGroup { Part = part.Value, SortOrder = exam.Groups.Count + 1 };
                        groupLine = line;
                        exam.Groups.Add(group);
                    }

                    var passage = new Passage { Content = value, SortOrder = group.Passages.Count + 1 };
                    group.Passages.Add(passage);
                    passageLines.Add((passage, line, group));
                    current = null;
                    append = s => passage.Content = Join(passage.Content, s, "\n");
                    break;

                case "QUESTION":
                    var n = Regex.Match(value, @"^(\d+)\s*(.*)$");
                    if (!n.Success)
                    {
                        current = null;
                        Error(line, "Sai số thứ tự", $"Không đọc được số câu từ \"{Shorten(value)}\".");
                        break;
                    }

                    var question = new Question { QuestionNumber = int.Parse(n.Groups[1].Value), Text = n.Groups[2].Value.Trim() };
                    exam.Questions.Add(question);
                    if (part != 5)
                    {
                        group?.Questions.Add(question);
                    }

                    current = new QuestionDraft { Question = question, Line = line, Part = part ?? 0 };
                    drafts.Add(current);
                    append = s => question.Text = Join(question.Text, s, "\n");
                    if (part == null)
                    {
                        Error(line, "Thiếu tag", $"Câu hỏi nằm ngoài [{StudentId}_PART].");
                    }
                    else if (part != 5 && group == null)
                    {
                        Error(line, "Thiếu tag", $"Câu hỏi Part {part} chưa có [{StudentId}_PASSAGE] phía trước.");
                    }

                    break;

                case "A" or "B" or "C" or "D":
                    if (current == null)
                    {
                        Error(line, "Thiếu tag", $"Phương án {tag} không thuộc câu hỏi nào (thiếu [{StudentId}_QUESTION]).");
                        break;
                    }

                    if (current.Question.Options.Any(o => o.Label == tag))
                    {
                        Error(line, "Trùng phương án", $"Câu {current.Question.QuestionNumber} có hai phương án {tag}.");
                        break;
                    }

                    var option = new Option { Label = tag, Text = value };
                    current.Question.Options.Add(option);
                    append = s => option.Text = Join(option.Text, s, "\n");
                    break;

                case "ANSWER":
                    if (current == null)
                    {
                        Error(line, "Thiếu tag", $"Đáp án đúng không thuộc câu hỏi nào (thiếu [{StudentId}_QUESTION]).");
                        break;
                    }

                    current.Answer = value.ToUpperInvariant();
                    current.AnswerLine = line;
                    break;

                case "HINT":
                    if (current == null)
                    {
                        Error(line, "Thiếu tag", $"Gợi ý không thuộc câu hỏi nào (thiếu [{StudentId}_QUESTION]).");
                        break;
                    }

                    var hinted = current.Question;
                    hinted.Hint = value;
                    append = s => hinted.Hint = Join(hinted.Hint, s, "\n");
                    break;

                default:
                    Error(line, "Sai tag", $"Tag [{StudentId}_{tag}] không được hỗ trợ.");
                    break;
            }
        }

        CheckEmptyGroup();

        foreach (var (_, line, g) in passageLines.Where(p => string.IsNullOrWhiteSpace(p.Passage.Content)))
        {
            errors.Add(new(line, null, "Thiếu nội dung", $"Một đoạn văn của nhóm thứ {g.SortOrder} (Part {g.Part}) chưa có nội dung."));
        }

        if (string.IsNullOrWhiteSpace(exam.Title))
        {
            errors.Add(new(0, null, "Thiếu tag", $"Thiếu [{StudentId}_TITLE] (tên đề)."));
        }
        else if (exam.Title.Length > Exam.MaxTitleLength)
        {
            errors.Add(new(0, null, "Sai tag", $"Tên đề dài quá {Exam.MaxTitleLength} ký tự."));
        }

        var previous = 100;
        var seen = new Dictionary<string, int>();
        foreach (var d in drafts)
        {
            var q = d.Question;
            var no = q.QuestionNumber;

            if (no != previous + 1)
            {
                errors.Add(new(d.Line, no, "Sai số thứ tự", no > previous + 1
                    ? $"Phát hiện câu {no} đứng ngay sau câu {previous} (bị thiếu câu {Range(previous + 1, no - 1)})."
                    : $"Câu {no} đứng sau câu {previous} (sai thứ tự hoặc trùng số câu)."));
            }

            previous = no;

            var expectedPart = no switch { >= 101 and <= 130 => 5, >= 131 and <= 146 => 6, >= 147 and <= 200 => 7, _ => 0 };
            if (expectedPart == 0)
            {
                errors.Add(new(d.Line, no, "Sai số thứ tự", $"Câu {no} nằm ngoài khoảng 101–200."));
            }
            else if (d.Part != 0 && expectedPart != d.Part)
            {
                errors.Add(new(d.Line, no, "Sai số thứ tự", $"Câu {no} thuộc Part {expectedPart} nhưng nằm trong Part {d.Part}."));
            }

            // Part 6: chỗ trống nằm trong đoạn văn nên câu hỏi được phép chỉ có số câu
            if (d.Part != 6 && string.IsNullOrWhiteSpace(q.Text))
            {
                errors.Add(new(d.Line, no, "Thiếu nội dung", $"Câu {no} chưa có nội dung câu hỏi."));
            }

            var present = Labels.Where(l => q.Options.Any(o => o.Label == l && !string.IsNullOrWhiteSpace(o.Text))).ToList();
            var missing = Labels.Except(present).ToList();
            if (missing.Count > 0)
            {
                errors.Add(new(d.Line, no, "Thiếu đáp án", present.Count == 0
                    ? $"Câu {no} chưa có phương án nào."
                    : $"Câu {no} chỉ có {present.Count} phương án ({string.Join(", ", present)}), thiếu phương án {string.Join(", ", missing)}."));
            }

            if (string.IsNullOrEmpty(d.Answer))
            {
                errors.Add(new(d.Line, no, "Chưa đánh dấu đúng", $"Câu {no} chưa được đánh dấu đáp án đúng bằng [{StudentId}_ANSWER]."));
            }
            else if (!Labels.Contains(d.Answer))
            {
                errors.Add(new(d.AnswerLine, no, "Chưa đánh dấu đúng", $"Đáp án đúng của câu {no} là \"{Shorten(d.Answer)}\", phải là A, B, C hoặc D."));
            }
            else
            {
                foreach (var o in q.Options)
                {
                    o.IsCorrect = o.Label == d.Answer;
                }
            }

            if (missing.Count == 0)
            {
                var key = Normalize(q.Text) + "|" + string.Join("|", q.Options.OrderBy(o => o.Label).Select(o => Normalize(o.Text)));
                if (seen.TryGetValue(key, out var firstNo))
                {
                    errors.Add(new(d.Line, no, "Câu trùng lặp", $"Nội dung câu {no} trùng lặp với câu {firstNo} trong cùng đề thi."));
                }
                else
                {
                    seen[key] = no;
                }
            }

            q.ShuffleOptions |= exam.ShuffleOptions;
        }

        if (drafts.Count != TotalQuestions)
        {
            errors.Add(new(0, null, "Sai số lượng câu", $"Đề có {drafts.Count} câu, cần đúng {TotalQuestions} câu (101–200)."));
        }

        return (exam, errors.OrderBy(e => e.Line).ToList());
    }

    private static string Join(string a, string b, string separator) => string.IsNullOrEmpty(a) ? b : a + separator + b;

    private static string Normalize(string s) => Regex.Replace(s ?? "", @"\s+", " ").Trim().ToLowerInvariant();

    private static string Range(int from, int to) => from == to ? from.ToString() : $"{from}–{to}";

    private static string Shorten(string s) => s.Length <= 60 ? s : s[..60] + "…";
}
