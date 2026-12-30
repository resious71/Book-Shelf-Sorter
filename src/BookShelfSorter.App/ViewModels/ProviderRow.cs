using System.Globalization;
using BookShelfSorter.Core.Online;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BookShelfSorter.App.ViewModels;

/// <summary>설정 창의 온라인 서비스 하나.</summary>
public sealed partial class ProviderRow(ProviderInfo info, OnlineClient client, string? saved, int limit, bool isEnabled) : KeyRow(saved, (key, ct) => client.CheckKeyAsync(info.Id, key, ct))
{
    public ProviderInfo Info { get; } = info;
    /// <summary>이 서비스를 쓸지 여부(R96). 꺼도 키는 그대로 둔다.</summary>
    [ObservableProperty] public partial bool IsEnabled { get; set; } = isEnabled;
    [ObservableProperty] public partial string Limit { get; set; } = limit.ToString(CultureInfo.InvariantCulture);
    /// <summary>하루 최대 조회 수. 잘못 적었으면 null.</summary>
    public int? LimitValue => int.TryParse(Limit.Trim(), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var value) && value >= 0 ? value : null;
}
