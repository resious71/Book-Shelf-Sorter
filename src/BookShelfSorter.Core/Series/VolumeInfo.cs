using System.Globalization;

namespace BookShelfSorter.Core.Series;

public enum VolumeKind
{
    /// <summary>숫자 권수.</summary>
    Number,
    /// <summary>상/중/하. 상=1, 중=2, 하=3이며, 상·하만 있어도 빠진 권이 아니다.</summary>
    Position,
    /// <summary>외전. 번호가 없을 수 있다.</summary>
    Side,
}

/// <summary>책 한 파일이 담은 권수. 합본은 <see cref="End"/>가 있다.</summary>
/// <param name="Part">"2부 3권"의 2.</param>
/// <param name="IsWeak">"왕좌의 게임 1"처럼 단위 없이 숫자만 있어, 혼자서는 권수라고 확신할 수 없다.</param>
public sealed record VolumeInfo(VolumeKind Kind, decimal? Start, decimal? End = null, int? Part = null, bool IsWeak = false)
{
    /// <summary>같은 권인지 비교하는 값. 표기의 확실함은 비교하지 않는다.</summary>
    public (VolumeKind, decimal?, decimal?, int?) Identity => (Kind, Start, End, Part);

    public string Text
    {
        get
        {
            var body = Kind switch
            {
                VolumeKind.Position when End is not null => "상-하",
                VolumeKind.Position => Start switch { 1 => "상", 2 => "중", _ => "하" },
                VolumeKind.Side => Start is null ? "외전" : $"외전 {Range()}",
                _ => Start is null ? "" : $"{Range()}권",
            };
            return Part is null ? body : $"{Part}부 {body}".TrimEnd();
        }
    }

    /// <summary>1권, 2권, 10권 순서로 정렬하기 위한 값.</summary>
    public decimal Order => (Part ?? 0) * 100_000m + (Start ?? 0);

    private string Range() => End is null ? Format(Start) : $"{Format(Start)}-{Format(End)}";

    private static string Format(decimal? value) => value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
}
