using System.Data.Common;
using System.IO;
using BookShelfSorter.Core.Ai;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.App.ViewModels;

/// <summary>AI 분류에 필요한 키, 저장된 답, 요청 기능을 한곳에 모은다.</summary>
public sealed class AiAccess(string dataDirectory, KeyStore keys)
{
    public const string KeyUrl = "https://platform.claude.com/settings/keys";
    public const string ConsentTitle = "AI 분류를 사용할까요?";
    public const string ConsentText =
        """
        다른 방법으로 장르를 정하지 못했거나 제목으로만 추정한 책을 Anthropic의 Claude에 물어봅니다.

        보내는 정보: 파일명, 파일에 적힌 제목과 저자, 내 장르 목록
        보내지 않는 정보: 책 본문, 스캔 PDF에서 읽은 글자, 파일 위치

        받는 곳: Anthropic(미국). 내 API 키를 함께 보내고, IP 주소도 알려집니다. Anthropic은 보낸 내용을 30일 동안 보관할 수 있습니다.

        유료 서비스입니다. 요금은 내 API 키의 계정에 청구됩니다. 묻기 전에 권수와 예상 비용을 매번 보여주며, 정해 둔 한 달 한도에 닿으면 멈춥니다.
        """;

    private readonly AiStore _store = new(dataDirectory);
    public AiClient Client { get; } = new();
    public KeyStore Keys => keys;

    public string? LoadKey()
    {
        try { return keys.LoadClaude(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>이번 달에 쓴 금액(백만분의 1달러). 읽지 못하면 null.</summary>
    public long? UsedThisMonth()
    {
        try { return _store.UsedThisMonth(); }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException) { return null; }
    }

    public AiStage CreateStage(AppSettings settings, CancellationToken stop, Func<AiEstimate, Task<bool>> confirm) => new(Client, _store, new AiOptions
    {
        Key = LoadKey() ?? "", Model = AiModel.Of(settings.AiModel), MonthlyLimit = (long)(settings.AiMonthlyLimit * 1_000_000), Stop = stop, Confirm = confirm,
    });

    /// <summary>저장된 답만 쓴다. 외부로 아무것도 보내지 않는다.</summary>
    public AiStage CreateSavedStage(AppSettings settings) => new(Client, _store, new AiOptions { Model = AiModel.Of(settings.AiModel), SavedOnly = true });

    public static string Describe(AiEstimate x)
    {
        var questions = x.Questions == x.Books ? "" : $" (시리즈를 묶어 {x.Questions:N0}건으로 질문)";
        var left = Math.Max(0, x.Limit - x.Used);
        var warning = x.Cost <= left ? "" : $"{Environment.NewLine}{Environment.NewLine}남은 한도보다 예상 비용이 큽니다. 한도에 닿으면 멈추고, 받은 답까지만 씁니다.";
        return $"""
            대상: {x.Books:N0}권{questions}
            모델: {x.Model.Name}
            예상 비용: 약 {AiStage.Dollars(x.Cost)} (실제 요금은 다를 수 있습니다)
            이번 달 사용: {AiStage.Dollars(x.Used)} / 한도 {AiStage.Dollars(x.Limit)}

            파일명, 제목, 저자와 장르 목록만 보냅니다. 건너뛰면 AI 없이 분류를 마칩니다.
            """ + warning;
    }
}
