namespace BookShelfSorter.Core.Classification;

/// <summary>무엇을 보고 분류했는지. 뒤에 있을수록 우선한다.</summary>
public enum ClassificationSource
{
    None,
    Automatic,
    /// <summary>같은 시리즈나 같은 책이 이미 정리된 위치.</summary>
    Shelf,
    Rule,
    Manual,
}

/// <summary>자동 분류에 쓴 정보.</summary>
public enum ClassificationMethod
{
    FileInfo,
    Online,
    Ocr,
    Ai,
}

public enum Confidence
{
    None,
    Low,
    Medium,
    High,
}

/// <param name="Genre">판별하지 못했으면 null(미분류).</param>
/// <param name="SubGenre">장르만 알면 null(기타).</param>
/// <param name="Basis">사용자에게 보여줄 분류 근거(R12).</param>
/// <param name="IsProvisional">더 정확한 단계가 있으면 다시 판별해야 하는 결과. 뒤 단계가 답을 못 찾으면 이 값을 쓴다.</param>
public sealed record Classification(
    string? Genre, string? SubGenre, ClassificationSource Source, Confidence Confidence, string Basis, bool IsProvisional = false)
{
    public static readonly Classification Unknown = new(null, null, ClassificationSource.None, Confidence.None, "장르를 알 수 있는 정보가 없음", true);

    public ClassificationMethod Method { get; init; }

    /// <summary>근거로 쓴 온라인 서점의 상품 페이지(R97).</summary>
    public string? Link { get; init; }

    /// <summary>여러 결과 중 하나를 고를 때 쓰는 순서.</summary>
    public (int, int, int, int) Rank =>
        ((int)Source, IsProvisional ? 0 : 1, (int)Confidence, SubGenre is null ? 0 : 1);
}
