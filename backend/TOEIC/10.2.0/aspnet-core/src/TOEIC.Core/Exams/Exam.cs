using System;
using System.Collections.Generic;
using Abp.Domain.Entities;

namespace TOEIC.Exams;

public enum ExamStatus
{
    Draft = 0,
    Published = 1
}

public class Exam : Entity
{
    public const int MaxTitleLength = 256;

    public string Title { get; set; }
    public ExamStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public bool ShuffleQuestions { get; set; }
    public bool ShuffleOptions { get; set; }

    public ICollection<QuestionGroup> Groups { get; set; } = new List<QuestionGroup>();
    public ICollection<Question> Questions { get; set; } = new List<Question>();
}
