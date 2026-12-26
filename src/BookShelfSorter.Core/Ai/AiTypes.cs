namespace BookShelfSorter.Core.Ai;

/// <param name="InputPrice">입력 100만 토큰의 가격(달러). 달러/100만 토큰은 백만분의 1달러/토큰과 같다.</param>
public sealed record AiModel(string Id, string Name, decimal InputPrice, decimal OutputPrice)
{
    // 가격 확인: 2026-12-25, https://platform.claude.com/docs/en/about-claude/pricing
    public static IReadOnlyList<AiModel> All { get; } =
    [
        new("claude-opus-5-6", "Claude Opus 5.6", 4, 20),
        new("claude-sonnet-5-6", "Claude Sonnet 5.6", 2, 10),
        new("claude-haiku-5-5", "Claude Haiku 5.5", 0.10m, 0.50m),
    ];

    public static AiModel Default => All[0];
    public static AiModel Of(string? id) => All.FirstOrDefault(x => x.Id == id) ?? Default;

    /// <summary>요금을 백만분의 1달러 단위로 올림해 구한다.</summary>
    public long Cost(long input, long output) => (long)Math.Ceiling(input * InputPrice + output * OutputPrice);
}

/// <summary>AI에 보내는 책 정보의 전부. 파일명, 제목, 저자만 담을 수 있다(R9).</summary>
public sealed record AiBook(string File, string? Title, string? Author);

/// <param name="Label">장르 목록에서 고른 항목. 모르면 null.</param>
public sealed record AiChoice(string? Label, bool IsSure);

/// <param name="Choices">보낸 책의 순서와 같다. 답이 없거나 받아들일 수 없으면 null.</param>
/// <param name="IsRejected">답이 잘렸거나, 거절되었거나, 형식을 지키지 못했다. 책을 나눠 다시 물으면 된다.</param>
public sealed record AiReply(IReadOnlyList<AiChoice?> Choices, long InputTokens, long OutputTokens, bool IsRejected = false);

/// <summary>실행 전에 보여줄 권수와 예상 비용(R8). 금액은 백만분의 1달러 단위다.</summary>
public sealed record AiEstimate(AiModel Model, int Books, int Questions, long Cost, long Used, long Limit);

public enum AiFailure
{
    InvalidKey,
    /// <summary>크레딧이 없거나 모델을 쓸 권한이 없다.</summary>
    NotAllowed,
    /// <summary>요청이 너무 많거나 Claude Console에서 정한 한도에 닿았다.</summary>
    LimitReached,
    Offline,
    Temporary,
}

/// <summary>AI 요청 실패. 키가 섞이지 않도록 원래 예외와 서버의 문구는 담지 않는다.</summary>
/// <param name="mayBeBilled">응답을 받지 못해 요금이 나왔는지 알 수 없다.</param>
public sealed class AiException(AiFailure failure, bool mayBeBilled = false) : Exception(Describe(failure))
{
    public AiFailure Failure { get; } = failure;
    public bool MayBeBilled { get; } = mayBeBilled;

    private static string Describe(AiFailure failure) => failure switch
    {
        AiFailure.InvalidKey => "AI: API 키가 올바르지 않습니다.",
        AiFailure.NotAllowed => "AI: 요청이 거절되었습니다. Claude Console에서 크레딧과 모델 사용 권한을 확인해 주세요.",
        AiFailure.LimitReached => "AI: 요청이 많거나 Claude Console의 사용 한도에 닿았습니다. 잠시 뒤 다시 시도해 주세요.",
        AiFailure.Offline => "AI: 연결할 수 없습니다. 인터넷 연결을 확인해 주세요.",
        _ => "AI: 서비스가 응답하지 않거나 오류를 보냈습니다.",
    };
}
