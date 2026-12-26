using BookShelfSorter.Core.Ai;
using BookShelfSorter.Core.Online;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BookShelfSorter.App.ViewModels;

/// <summary>설정 창의 키 하나. 저장된 키는 화면에 보여주지 않는다.</summary>
/// <param name="check">키를 쓸 수 있는지 서비스에 확인한다.</param>
public partial class KeyRow(string? saved, Func<string, CancellationToken, Task> check) : ObservableObject
{
    /// <summary>새로 입력한 키. 비어 있으면 저장된 키를 그대로 둔다.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(State), nameof(StateTone)), NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(RemoveCommand))]
    public partial string NewKey { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(State), nameof(StateTone)), NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(RemoveCommand))]
    public partial bool IsRemoved { get; set; }
    [ObservableProperty] public partial string Result { get; set; } = "";
    [ObservableProperty] public partial string ResultTone { get; set; } = "";

    public string State => NewKey.Trim().Length > 0 ? "저장하면 적용" : IsRemoved ? "저장하면 삭제" : saved is not null ? "키 저장됨" : "키 없음";
    public string StateTone => NewKey.Trim().Length > 0 || IsRemoved ? "Caution" : saved is not null ? "Good" : "Normal";
    private string? Key => NewKey.Trim() is { Length: > 0 } key ? key : IsRemoved ? null : saved;
    public bool HasKey => Key is not null;
    public bool IsKeyChanged => Key != saved;
    /// <summary>저장할 키. 지우면 null.</summary>
    public string? KeyToSave => Key;

    partial void OnNewKeyChanged(string value) => Show("", "");

    private void Show(string text, string tone) => (Result, ResultTone) = (text, tone);

    [RelayCommand(CanExecute = nameof(HasKey))]
    private async Task CheckAsync(CancellationToken ct)
    {
        Show("확인하는 중입니다.", "Normal");
        try
        {
            await check(Key!, ct);
            Show("사용할 수 있는 키입니다.", "Good");
        }
        catch (Exception e) when (e is ProviderException or AiException)
        {
            Show(e.Message, "Bad");
        }
        catch (OperationCanceledException)
        {
            Show("", "");
        }
    }

    [RelayCommand(CanExecute = nameof(HasKey))]
    private void Remove()
    {
        NewKey = "";
        IsRemoved = saved is not null;
        Show("", "");
    }
}
