using System.Collections.Generic;
using Abp.Domain.Entities;

namespace TOEIC.Exams;

/// <summary>Nhóm câu hỏi dùng chung đoạn văn (Part 6, 7). Part 5 không có nhóm.</summary>
public class QuestionGroup : Entity
{
    public int ExamId { get; set; }
    public Exam Exam { get; set; }
    public int Part { get; set; }
    public int SortOrder { get; set; }

    public ICollection<Passage> Passages { get; set; } = new List<Passage>();
    public ICollection<Question> Questions { get; set; } = new List<Question>();
}
