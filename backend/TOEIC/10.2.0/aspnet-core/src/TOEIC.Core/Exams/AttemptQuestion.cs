using Abp.Domain.Entities;

namespace TOEIC.Exams;

public class AttemptQuestion : Entity
{
    public const int MaxDisplayOrderLength = 64;

    public int AttemptId { get; set; }
    public Attempt Attempt { get; set; }
    public int QuestionId { get; set; }
    public Question Question { get; set; }

    /// <summary>Vị trí câu trong bài làm (sau khi hoán vị câu hỏi).</summary>
    public int SortOrder { get; set; }

    /// <summary>JSON mảng Option.Id theo thứ tự hiển thị sau khi hoán vị, vd "[12,10,13,11]".</summary>
    public string DisplayOrder { get; set; }

    public int? SelectedOptionId { get; set; }
    public Option SelectedOption { get; set; }
}
