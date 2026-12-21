using System.Collections.Generic;
using Abp.Domain.Entities;

namespace TOEIC.Exams;

public class Question : Entity
{
    public int ExamId { get; set; }
    public Exam Exam { get; set; }

    /// <summary>Null với Part 5.</summary>
    public int? GroupId { get; set; }
    public QuestionGroup Group { get; set; }

    /// <summary>101–200, unique trong một đề.</summary>
    public int QuestionNumber { get; set; }
    public string Text { get; set; }
    public string Hint { get; set; }
    public bool ShuffleOptions { get; set; }

    /// <summary>Đáp án đúng được đánh dấu bằng Option.IsCorrect.</summary>
    public ICollection<Option> Options { get; set; } = new List<Option>();
}
