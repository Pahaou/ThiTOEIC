using System;
using System.Collections.Generic;
using Abp.Domain.Entities;
using TOEIC.Authorization.Users;

namespace TOEIC.Exams;

public class Attempt : Entity
{
    public long UserId { get; set; }
    public User User { get; set; }
    public int ExamId { get; set; }
    public Exam Exam { get; set; }

    public DateTime StartedAt { get; set; }
    public DateTime DeadlineAt { get; set; }
    public DateTime? SubmittedAt { get; set; }

    public int CorrectCount { get; set; }
    public int WrongCount { get; set; }
    public int SkippedCount { get; set; }

    public ICollection<AttemptQuestion> Questions { get; set; } = new List<AttemptQuestion>();
}
