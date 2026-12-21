using Abp.Domain.Entities;

namespace TOEIC.Exams;

public class Option : Entity
{
    public const int MaxLabelLength = 1;

    public int QuestionId { get; set; }
    public Question Question { get; set; }

    /// <summary>A, B, C hoặc D.</summary>
    public string Label { get; set; }
    public string Text { get; set; }
    public bool IsCorrect { get; set; }
}
