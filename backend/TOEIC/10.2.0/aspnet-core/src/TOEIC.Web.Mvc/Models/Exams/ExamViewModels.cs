using System.Collections.Generic;
using TOEIC.Exams;

namespace TOEIC.Web.Models.Exams;

public record ExamListItem(int Id, string Title, ExamStatus Status, int QuestionCount);

public record ExamPreviewViewModel(Exam Exam, Question Selected);

public record ExamAttemptStat(string Title, int Attempts);

public record WrongQuestionStat(int QuestionNumber, string ExamTitle, int Part, int WrongPercent);

public record ExamStatsViewModel(
    int AttemptCount,
    double AverageCorrect,
    int PublishedCount,
    List<ExamAttemptStat> PerExam,
    List<WrongQuestionStat> TopWrong);
