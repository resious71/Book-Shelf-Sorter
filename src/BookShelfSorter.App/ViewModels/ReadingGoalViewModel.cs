using BookShelfSorter.Core.Reading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

public sealed record GoalChoice(int Value, string Name);

/// <summary>독서대 첫 화면의 독서 목표(R113).</summary>
public sealed partial class ReadingGoalViewModel(MainViewModel main) : ObservableObject
{
    private const string None = "정하지 않음";
    private ReadingLog? _log;

    public IReadOnlyList<GoalChoice> MinuteChoices { get; } = Choices([5, 10, 15, 20, 30, 40, 50, 60, 90, 120, 180], main.Settings.ReadingGoalMinutes, x => $"하루 {x}분");
    public IReadOnlyList<GoalChoice> BookChoices { get; } = Choices([1, 2, 3, 5, 10, 12, 15, 20, 24, 30, 36, 40, 50, 60, 80, 100, 150, 200, 300], main.Settings.ReadingGoalBooks, x => $"한 해 {x}권");

    public int Minutes
    {
        get => main.Settings.ReadingGoalMinutes;
        set
        {
            if (value == Minutes) return;
            main.SaveSettings(main.Settings with { ReadingGoalMinutes = value });
            OnPropertyChanged();
            Update();
        }
    }

    public int Books
    {
        get => main.Settings.ReadingGoalBooks;
        set
        {
            if (value == Books) return;
            main.SaveSettings(main.Settings with { ReadingGoalBooks = value });
            OnPropertyChanged();
            Update();
        }
    }

    [ObservableProperty] public partial string DayText { get; set; } = "";
    [ObservableProperty] public partial string DayNote { get; set; } = "";
    [ObservableProperty] public partial double DayProgress { get; set; }
    [ObservableProperty] public partial string YearTitle { get; set; } = "";
    [ObservableProperty] public partial string YearText { get; set; } = "";
    [ObservableProperty] public partial string YearNote { get; set; } = "";
    [ObservableProperty] public partial double YearProgress { get; set; }

    public void Show(ReadingLog log)
    {
        _log = log;
        Update();
    }

    private void Update()
    {
        if (_log is null) return;
        var today = DateTime.Today;
        var x = ReadingGoal.Build(_log, Minutes, Books, today);
        var read = Math.Floor(x.Today.TotalMinutes);
        DayText = x.Minutes == 0 ? $"{read:N0}분" : $"{read:N0}분 / {x.Minutes:N0}분";
        DayNote = x.Minutes == 0 ? "하루 목표를 정하면 이룬 정도를 보여줍니다."
            : $"{(x.IsDayMet ? "오늘 목표를 이루었습니다" : $"{x.Minutes - read:N0}분 남음")} · 이번 달에 {x.DaysMet:N0}일 달성";
        DayProgress = x.DayProgress;
        YearTitle = $"{today:yyyy}년에 다 읽은 책";
        YearText = x.Books == 0 ? $"{x.Finished:N0}권" : $"{x.Finished:N0}권 / {x.Books:N0}권";
        YearNote = x.Books == 0 ? "한 해 목표를 정하면 이룬 정도를 보여줍니다."
            : x.IsYearMet ? "올해 목표를 이루었습니다" : $"{x.Books - x.Finished:N0}권 남음 · {Pace(x.Finished - x.Expected)}";
        YearProgress = x.YearProgress;
    }

    private static string Pace(int ahead) => ahead == 0 ? "계획대로 읽는 중" : $"계획보다 {Math.Abs(ahead):N0}권 {(ahead > 0 ? "빠름" : "늦음")}";

    /// <param name="saved">저장된 목표. 목록에 없는 값이면 더해서 그대로 보여준다.</param>
    private static IReadOnlyList<GoalChoice> Choices(int[] values, int saved, Func<int, string> name) =>
        [new(0, None), .. values.Append(saved).Where(x => x > 0).Distinct().Order().Select(x => new GoalChoice(x, name(x)))];
}
