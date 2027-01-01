namespace BookShelfSorter.Core.Reading;

public enum ReaderTheme { Light, Sepia, Dark }

public enum ReaderLayout
{
    /// <summary>화면이 넓으면 두 쪽, 좁으면 한 쪽.</summary>
    Auto,
    One,
    Two,
    /// <summary>쪽으로 나누지 않고 내려 읽는다. 쪽이 정해진 책은 한 쪽 보기로 연다.</summary>
    Scroll,
}

/// <summary>독서대의 보기 설정(R99). 모든 책에 함께 쓴다.</summary>
public sealed record ReaderSettings
{
    public const int MinFont = 60, MaxFont = 300;

    public ReaderTheme Theme { get; init; }
    /// <summary>글꼴 이름. 비어 있으면 책에 정해진 글꼴을 쓴다.</summary>
    public string Font { get; init; } = "";
    /// <summary>글자 크기(%).</summary>
    public int FontSize { get; init; } = 100;
    /// <summary>줄 간격. 0이면 책에 정해진 값을 쓴다.</summary>
    public double LineHeight { get; init; }
    /// <summary>여백. 0 좁게, 1 보통, 2 넓게.</summary>
    public int Margin { get; init; } = 1;
    public ReaderLayout Layout { get; init; }
    /// <summary>쪽이 정해진 책을 너비에 맞춘다. 아니면 한 쪽이 모두 보이게 맞춘다.</summary>
    public bool FitWidth { get; init; }
    /// <summary>책장 넘김 효과(R100).</summary>
    public bool TurnPages { get; init; } = true;
    /// <summary>소리 내어 읽는 음성의 이름. 비어 있으면 한국어 음성을 고른다.</summary>
    public string Voice { get; init; } = "";
    public double VoiceRate { get; init; } = 1;
    /// <summary>형광펜 도구의 색(R118).</summary>
    public string PenColor { get; init; } = "yellow";
    /// <summary>펜의 색(R119).</summary>
    public string InkColor { get; init; } = "red";
}
