using Abp.Domain.Entities;

namespace TOEIC.Exams;

public class Passage : Entity
{
    public int GroupId { get; set; }
    public QuestionGroup Group { get; set; }
    public string Content { get; set; }
    public string ImagePath { get; set; }
    public int SortOrder { get; set; }
}
