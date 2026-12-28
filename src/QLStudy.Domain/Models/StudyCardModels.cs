namespace QLStudy.Domain.Models;

public sealed class StudyCardContentPayload
{
    public List<StudyCardFormulaItem> Formulas { get; set; } = [];
    public List<StudyCardExampleItem> Examples { get; set; } = [];
    public List<StudyCardQuizItem> Quizzes { get; set; } = [];
    public List<StudyCardExerciseItem> Exercises { get; set; } = [];
}

public sealed class StudyCardFormulaItem
{
    public string Name { get; set; } = string.Empty;
    public string Expression { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
}

public sealed class StudyCardExampleItem
{
    public string Problem { get; set; } = string.Empty;
    public string Solution { get; set; } = string.Empty;
}

public sealed class StudyCardQuizItem
{
    public string Question { get; set; } = string.Empty;
    public List<string> Options { get; set; } = [];
    public int CorrectIndex { get; set; }
    public string Explanation { get; set; } = string.Empty;
}

public sealed class StudyCardExerciseItem
{
    public string Level { get; set; } = "Cơ bản";
    public string Problem { get; set; } = string.Empty;
    public string Hint { get; set; } = string.Empty;
    public string Solution { get; set; } = string.Empty;
}
