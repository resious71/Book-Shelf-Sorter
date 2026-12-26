using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BookShelfSorter.Core.Classification;

namespace BookShelfSorter.Core.Series;

/// <summary>숫자가 있지만 권수로 보지 않은 이유(R22).</summary>
public enum NumberDoubt
{
    None,
    /// <summary>"1984"처럼 제목 전체가 숫자.</summary>
    WholeTitle,
    /// <summary>"파이썬 3"처럼 버전일 수 있는 숫자.</summary>
    Version,
    /// <summary>"트렌드 코리아 2024"처럼 연도이거나 너무 큰 숫자.</summary>
    Year,
    /// <summary>"책 (1)"처럼 복사본 번호일 수 있는 숫자.</summary>
    CopyNumber,
}

/// <summary>파일명이나 제목 한 줄에서 분리한 정보.</summary>
public sealed record ParsedName
{
    /// <summary>권수, 저자, 꼬리표를 뺀 제목.</summary>
    public required string Title { get; init; }
    public VolumeInfo? Volume { get; init; }
    public NumberDoubt Doubt { get; init; }
    /// <summary>권수인지 알 수 없는 숫자까지 뺀 제목. 비슷한 책이 있는지 확인할 때 쓴다.</summary>
    public required string BaseTitle { get; init; }
    public IReadOnlyList<string> Authors { get; init; } = [];
    /// <summary>저자일 수도 있는 부분. 사용자 규칙과 비교할 때 쓰고, 시리즈를 나누는 근거로는 쓰지 않는다.</summary>
    public IReadOnlyList<string> PossibleAuthors { get; init; } = [];
    /// <summary>"[판타지]"처럼 장르로 보이는 꼬리표.</summary>
    public IReadOnlyList<string> GenreTags { get; init; } = [];
    public string? Subtitle { get; init; }
    public bool IsComplete { get; init; }
}

/// <summary>한국어 이북에서 흔한 파일명 형태를 제목, 저자, 권수로 나눈다(R18).</summary>
public static partial class FileNameParser
{
    private sealed class State
    {
        public VolumeInfo? BracketVolume;
        public VolumeInfo? LeadingVolume;
        public bool CopyNumber;
        public bool Complete;
        public readonly List<string> Authors = [];
        public readonly List<string> Possible = [];
        public readonly List<string> Tags = [];
        public readonly List<string> Unknown = [];
    }

    private sealed record Segment(string Text, VolumeInfo? Volume, string Rest);

    /// <param name="knownAuthors">파일 정보에서 읽은 저자. 제목과 저자의 순서를 판단하는 데 쓴다.</param>
    public static ParsedName Parse(string name, IReadOnlyList<string>? knownAuthors = null)
    {
        var known = (knownAuthors ?? []).Select(TextKey.ForAuthor).Where(x => x.Length > 0).ToHashSet();
        var state = new State();
        var text = Normalize(name);
        text = SplitUnderscores(text, state, known);
        text = TakeBrackets(text, state, known);
        // 텍스트 소설에서 흔한 "제목 1-100 @저자"
        if (AtAuthor().Match(text) is { Success: true } at)
        {
            state.Authors.AddRange(PersonName.Split(at.Groups["name"].Value));
            text = text[..at.Index];
        }
        text = TakeTrailingWords(text, state);
        text = TakeLeadingNumber(text, state);

        var segments = SplitSegments(text, known)
            .Select(x => ParseSegment(TakeTrailingWords(x, state))).Where(x => x.Text.Length > 0 || x.Volume is not null).ToList();
        if (!segments.Any(x => x.Text.Length > 0))
        {
            // "[왕좌의 게임] 1권"처럼 제목이 괄호 안에만 있는 경우.
            var title = state.Unknown.Concat(state.Authors).Concat(state.Possible).Concat(state.Tags).FirstOrDefault();
            if (title is not null)
            {
                state.Authors.Remove(title);
                state.Possible.Remove(title);
                state.Tags.Remove(title);
                segments.Insert(0, new Segment(title, null, ""));
            }
        }
        return Assemble(name, segments, state, known);
    }

    private static ParsedName Assemble(string original, List<Segment> segments, State state, HashSet<string> known)
    {
        var loose = segments.FirstOrDefault(x => x.Text.Length == 0)?.Volume;
        var named = segments.Where(x => x.Text.Length > 0).ToList();
        if (named.Count == 0)
        {
            var fallback = original.Trim();
            return new ParsedName { Title = fallback, BaseTitle = fallback, Volume = loose ?? state.BracketVolume, IsComplete = state.Complete };
        }

        var index = FindTitle(named, known);
        var main = named[index];
        var volume = main.Volume ?? loose ?? state.BracketVolume;
        var subtitles = new List<string>();
        for (var i = 0; i < named.Count; i++)
        {
            if (i == index) continue;
            var other = named[i];
            volume ??= other.Volume is { IsWeak: false } ? other.Volume : null;
            AddPerson(other.Text, state, known, subtitles);
        }
        if (main.Rest.Length > 0) AddPerson(main.Rest, state, known, subtitles);

        var title = main.Text;
        // "룬의 아이들 - 윈터러 1권"은 앞부분까지 제목이다.
        if (volume is not null && index > 0 && named[index - 1] is { Volume: null } front && subtitles.Remove(front.Text)) title = $"{front.Text} - {title}";
        // 권수가 없으면 부제목까지 있어야 다른 책과 구분된다.
        if (volume is null && subtitles.Count > 0) title = string.Join(" - ", subtitles.Prepend(title));
        volume ??= state.LeadingVolume;

        var doubt = NumberDoubt.None;
        var baseTitle = title;
        if (volume is null or { IsWeak: true } && WholeNumber().IsMatch(title)) (doubt, volume) = (NumberDoubt.WholeTitle, null);
        else if (volume is { IsWeak: true, Kind: VolumeKind.Number } && ReferenceEquals(volume, main.Volume) && Product().IsMatch(title))
        {
            title = $"{title} {volume.Start?.ToString("0.##", CultureInfo.InvariantCulture)}";
            (doubt, volume) = (NumberDoubt.Version, null);
        }
        else if (volume is null && LargeNumber().Match(title) is { Success: true } large)
        {
            baseTitle = large.Groups["title"].Value.Trim();
            doubt = NumberDoubt.Year;
        }
        else if (volume is null && ProductWithNumber().IsMatch(title)) doubt = NumberDoubt.Version;
        else if (volume is null && state.CopyNumber) doubt = NumberDoubt.CopyNumber;

        return new ParsedName
        {
            Title = title,
            BaseTitle = baseTitle,
            Volume = volume,
            Doubt = doubt,
            Authors = [.. state.Authors.Distinct()],
            PossibleAuthors = [.. state.Possible.Concat(state.Unknown).Concat(named.Where((_, i) => i != index).Select(x => x.Text)).Distinct().Except(state.Authors)],
            GenreTags = state.Tags,
            Subtitle = subtitles.Count > 0 ? string.Join(" - ", subtitles) : null,
            IsComplete = state.Complete,
        };
    }

    /// <summary>권수가 붙은 부분을 제목으로 본다. 없으면 저자가 아닌 첫 부분을 고른다.</summary>
    private static int FindTitle(List<Segment> named, HashSet<string> known)
    {
        var withVolume = named.FindIndex(x => x.Volume is not null);
        if (withVolume >= 0) return withVolume;
        if (named.Count == 1) return 0;
        var isKnown = named.Select(x => IsKnown(x.Text, known)).ToList();
        if (isKnown.Contains(true)) return Math.Max(0, isKnown.IndexOf(false));
        var first = PersonName.Judge(named[0].Text);
        var last = PersonName.Judge(named[^1].Text);
        // 양쪽 모두 이름처럼 보이면 흔한 순서인 "제목 - 저자"로 본다.
        return first > last ? 1 : 0;
    }

    private static bool IsKnown(string text, HashSet<string> known) =>
        known.Contains(TextKey.ForAuthor(text)) || PersonName.Split(text) is { Count: > 1 } many && many.Any(x => known.Contains(TextKey.ForAuthor(x)));

    private static void AddPerson(string text, State state, HashSet<string> known, List<string>? subtitles)
    {
        var name = text;
        var marked = AuthorSuffix().Match(name);
        if (marked.Success) name = marked.Groups["name"].Value.Trim();
        var likelihood = PersonName.Judge(name);
        if (marked.Success && name.Length > 1 || IsKnown(name, known) || likelihood == NameLikelihood.Likely) state.Authors.AddRange(PersonName.Split(name));
        else if (likelihood == NameLikelihood.Possible) state.Possible.AddRange(PersonName.Split(name));
        else subtitles?.Add(text);
    }

    private static string Normalize(string name)
    {
        // Ⅱ가 글자 II로 바뀌기 전에 숫자로 바꾼다.
        var text = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormC))
        {
            if (c is >= '\u2160' and <= '\u216B') text.Append(' ').Append(c - '\u2160' + 1);
            else if (c is >= '\u2460' and <= '\u2473') text.Append(' ').Append(c - '\u2460' + 1);
            else if (c is '\u301C' or '\uFF5E' or '\u223C') text.Append('~');
            else if (c is >= '\u2010' and <= '\u2015' or '\u2212') text.Append('-');
            else text.Append(c);
        }
        var result = text.ToString().Normalize(NormalizationForm.FormKC);
        result = QuoteMarks().Replace(result, " ");
        result = Complete().Replace(result, "완");
        return Spaces().Replace(result, " ").Trim();
    }

    private static string SplitUnderscores(string text, State state, HashSet<string> known)
    {
        if (!text.Contains('_')) return text;
        if (text.Contains(' ')) return Spaces().Replace(text.Replace("_", " - "), " ").Trim(' ', '-');
        var words = text.Split('_', StringSplitOptions.RemoveEmptyEntries);
        // "제목_1권_저자"의 저자를 떼어 낸다. 나머지 밑줄은 띄어쓰기로 본다.
        foreach (var at in new[] { words.Length - 1, 0 })
        {
            if (words.Length < 2 || !IsKnown(words[at], known) && PersonName.Judge(words[at]) != NameLikelihood.Likely) continue;
            state.Authors.AddRange(PersonName.Split(words[at]));
            words = [.. words.Where((_, i) => i != at)];
            break;
        }
        return string.Join(' ', words);
    }

    private static string TakeBrackets(string text, State state, HashSet<string> known)
    {
        for (var i = 0; i < 10 && Bracket().Match(text) is { Success: true } match; i++)
        {
            var leading = text[..match.Index].Trim().Length == 0;
            ReadBracket(match.Groups["text"].Value.Trim(), leading, state, known);
            text = Spaces().Replace(text.Remove(match.Index, match.Length).Insert(match.Index, " "), " ").Trim();
        }
        return text;
    }

    private static void ReadBracket(string content, bool leading, State state, HashSet<string> known)
    {
        if (CopyDigits().IsMatch(content))
        {
            if (leading) state.LeadingVolume ??= new VolumeInfo(VolumeKind.Number, int.Parse(content, CultureInfo.InvariantCulture), IsWeak: true);
            else state.CopyNumber = true;
            return;
        }
        content = TakeTrailingWords(content, state);
        if (content.Length == 0 || YearOnly().IsMatch(content)) return;
        if (PositionOnly().Match(content) is { Success: true } position)
        {
            state.BracketVolume ??= Position(position.Groups["p"].Value, weak: false);
            return;
        }
        var segment = ParseSegment(content);
        if (segment is { Text.Length: 0, Rest.Length: 0, Volume: { } volume })
        {
            state.BracketVolume ??= volume with { IsWeak = volume.IsWeak && content[0] != '0' };
            return;
        }
        if (GenreMapper.IsKnownName(content)) state.Tags.Add(content);
        else if (Noise().IsMatch(content)) return;
        else
        {
            var before = state.Authors.Count + state.Possible.Count;
            AddPerson(content, state, known, null);
            if (state.Authors.Count + state.Possible.Count == before) state.Unknown.Add(content);
        }
    }

    /// <summary>끝에 붙은 "완결", "텍본", "개정판" 같은 말을 뺀다.</summary>
    private static string TakeTrailingWords(string text, State state)
    {
        while (true)
        {
            var before = text;
            var complete = CompleteAtEnd().Match(text);
            if (complete.Success)
            {
                state.Complete = true;
                text = text[..complete.Index];
            }
            text = NoiseAtEnd().Replace(text, "");
            text = text.Trim(' ', '-', ',', '+', '.', '&');
            if (text == before) return text;
        }
    }

    private static string TakeLeadingNumber(string text, State state)
    {
        var match = LeadingNumber().Match(text);
        if (!match.Success) return text;
        var rest = text[match.Length..].Trim();
        if (!rest.Any(char.IsLetter)) return text;
        state.LeadingVolume ??= new VolumeInfo(VolumeKind.Number, decimal.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture),
            IsWeak: !match.Value.Contains('권'));
        return rest;
    }

    private static List<string> SplitSegments(string text, HashSet<string> known)
    {
        text = TwoVolumes().Replace(text, x =>
            int.Parse(x.Groups["b"].Value, CultureInfo.InvariantCulture) == int.Parse(x.Groups["a"].Value, CultureInfo.InvariantCulture) + 1
                ? $"{x.Groups["a"].Value}-{x.Groups["b"].Value}" : x.Value);
        text = SpacedRange().Replace(text, x =>
            int.Parse(x.Groups["b"].Value, CultureInfo.InvariantCulture) > int.Parse(x.Groups["a"].Value, CultureInfo.InvariantCulture)
                ? $"{x.Groups["a"].Value}-{x.Groups["b"].Value}" : x.Value);
        var parts = SpacedDash().Split(text).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        if (parts.Count != 1) return parts;

        // "묵향-전동조"처럼 띄어쓰기 없이 붙은 줄표는 한쪽이 사람 이름일 때만 나눈다.
        var sides = text.Split('-');
        if (sides.Length == 2 && sides.All(x => x.Trim().Length > 0) &&
            sides.Any(x => IsKnown(x, known) || PersonName.Judge(x) == NameLikelihood.Likely)) return [.. sides.Select(x => x.Trim())];
        var by = ByAuthor().Match(text);
        return by.Success && PersonName.Judge(by.Groups["name"].Value) != NameLikelihood.None
            ? [by.Groups["title"].Value.Trim(), by.Groups["name"].Value.Trim()]
            : parts;
    }

    /// <summary>한 부분에서 권수 표기를 찾아, 그 앞의 제목과 뒤에 남은 글자로 나눈다.</summary>
    private static Segment ParseSegment(string text)
    {
        if (Side().Match(text) is { Success: true } side)
            return Cut(text, side, new VolumeInfo(VolumeKind.Side, Number(side, "a"), RangeEnd(side)));

        var part = Part().Match(text);
        var found = Explicit().Match(text);
        if (part.Success)
        {
            var number = int.Parse(part.Groups["n"].Value, CultureInfo.InvariantCulture);
            if (found.Success && found.Index >= part.Index + part.Length)
                return Cut(text, part.Index, found.Index + found.Length, ToVolume(found) with { Part = number });
            var tail = text[(part.Index + part.Length)..].Trim(' ', '-', '.', ',');
            if (tail.Length > 0 && OnlyRange().Match(tail) is { Success: true } inner)
                return Cut(text, part.Index, text.Length, ToVolume(inner) with { Part = number });
            // "영웅문 1부 사조영웅전 3"
            if (!found.Success && WeakNumber().Match(tail) is { Success: true } last && last.Groups["n"].Length <= 3)
                return new Segment(text[..part.Index].Trim(' ', '-', '.', ','), new VolumeInfo(VolumeKind.Number, Number(last, "n"), Part: number), last.Groups["title"].Value.Trim());
            if (!found.Success) return Cut(text, part, new VolumeInfo(VolumeKind.Number, null, Part: number));
        }
        if (found.Success) return Cut(text, found, ToVolume(found));
        if (BareRange().Match(text) is { Success: true } range && Number(range, "a") < Number(range, "b") && !YearRange().IsMatch(range.Value))
            return Cut(text, range, ToVolume(range));
        if (PositionAtEnd().Match(text) is { Success: true } position)
            return Cut(text, position, Position(position.Groups["p"].Value, weak: !position.Groups["unit"].Success));
        if (WeakNumber().Match(text) is { Success: true } weak && weak.Groups["n"].Length <= 3)
            return new Segment(weak.Groups["title"].Value.Trim(' ', '-', '.', ','), new VolumeInfo(VolumeKind.Number, Number(weak, "n"), IsWeak: true), "");
        if (Roman().Match(text) is { Success: true } roman && RomanValue(roman.Groups["r"].Value) is { } value)
            return new Segment(roman.Groups["title"].Value.Trim(), new VolumeInfo(VolumeKind.Number, value, IsWeak: true), "");
        // "태백산맥 1~10 조정래"
        var space = text.LastIndexOf(' ');
        if (space > 0 && PersonName.Judge(text[(space + 1)..]) == NameLikelihood.Likely && ParseSegment(text[..space]) is { Volume: not null, Text.Length: > 0 } inside)
            return inside with { Rest = text[(space + 1)..] };
        return new Segment(text.Trim(), null, "");
    }

    private static Segment Cut(string text, Match match, VolumeInfo volume) => Cut(text, match.Index, match.Index + match.Length, volume);

    private static Segment Cut(string text, int start, int end, VolumeInfo volume)
    {
        char[] edges = [' ', '-', '.', ',', ':', '+', '~'];
        var before = text[..start].Trim(edges);
        var after = text[end..].Trim(edges);
        // "1권 왕좌의 게임"처럼 권수가 앞에 오면 뒤쪽이 제목이다.
        return before.Length == 0 ? new Segment(after, volume, "") : new Segment(before, volume, after);
    }

    private static VolumeInfo ToVolume(Match match)
    {
        if (match.Groups["total"].Success) return new VolumeInfo(VolumeKind.Number, 1, Number(match, "total"));
        return new VolumeInfo(VolumeKind.Number, Number(match, "a"), RangeEnd(match));
    }

    private static decimal? RangeEnd(Match match) => Number(match, "b") is { } end && end > Number(match, "a") ? end : null;

    private static decimal? Number(Match match, string group) =>
        match.Groups[group] is { Success: true } g ? decimal.Parse(g.Value, CultureInfo.InvariantCulture) : null;

    private static VolumeInfo Position(string value, bool weak)
    {
        if (value.Length > 1) return new VolumeInfo(VolumeKind.Position, 1, 3);
        return new VolumeInfo(VolumeKind.Position, value switch { "상" or "전" => 1, "중" => 2, _ => 3 }, IsWeak: weak);
    }

    private static decimal? RomanValue(string value) => value switch
    {
        "I" => 1, "II" => 2, "III" => 3, "IV" => 4, "V" => 5, "VI" => 6, "VII" => 7, "VIII" => 8, "IX" => 9, "X" => 10, "XI" => 11, "XII" => 12,
        _ => null,
    };

    private const string N = @"\d{1,4}(?:\.\d)?";
    private const string Range = @"(?<a>" + N + @")(?:\s*(?:권|화|회)?\s*[-~]\s*(?:제\s*)?(?<b>" + N + @"))?";

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[《》〈〉「」『』“”""]+")]
    private static partial Regex QuoteMarks();

    [GeneratedRegex(@"[\(\[\{【](?<text>[^\(\[\{【\)\]\}】]*)[\)\]\}】]")]
    private static partial Regex Bracket();

    [GeneratedRegex(@"完結|完|(?<![a-z])the\s+end(?![a-z])", RegexOptions.IgnoreCase)]
    private static partial Regex Complete();

    [GeneratedRegex(@"(?:^|(?<=[\s\d권화회편부집,\-)]))\s*(?:완결|완)$")]
    private static partial Regex CompleteAtEnd();

    [GeneratedRegex(@"^[1-9]\d?$")]
    private static partial Regex CopyDigits();

    [GeneratedRegex(@"^(19|20)\d\d년?$")]
    private static partial Regex YearOnly();

    [GeneratedRegex(@"^(?:(?<p>[상중하])(?:권|편)?|(?<p>[전후])편|(?<p>상\s*[,·/+-]?\s*(?:중\s*[,·/+-]?\s*)?하)(?:권|편)?)$")]
    private static partial Regex PositionOnly();

    [GeneratedRegex(@"(?:(?<=[\s\-,])(?<p>[상중하])(?<unit>권|편)?|(?<=[\s\-,])(?<p>[전후])(?<unit>편))$|^(?<p>[상중하])(?<unit>권)?$")]
    private static partial Regex PositionAtEnd();

    [GeneratedRegex(@"^(연재.*|단편|장편|중편|정발.*|번역.*|전자책|이북|e-?book|합본|스캔.*|교정.*|공유|최신.*|신간|한글.*|국내|외국|성인|19금?|19\+|전집|전권|양장.*|텍본|텍스트|txt|epub|pdf|mobi|고화질.*|개정.*|증보.*|완전판|특별판|보급판|한정판|리디.*|교보.*|예스24|알라딘|밀리.*|카카오.*|네이버.*|문피아|조아라|외전.*|후기.*|에필.*|본편.*|無\w*|kindle.*|retail|ocr|v\d.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    [GeneratedRegex(@"[\s,+&]*(?:(?:본편\s*[+,]\s*)?외전\s*(?:포함|완)|(?<=[\d권화완결]\s*[+,&]\s*)(?:외전|에필로그|후기)|후기\s*포함|\d\s*부\s*포함|(?<=[\s\d권화])연재\s*중|(?<=\s)(?:텍본|txt|epub|pdf|e-?book|전자책|합본|고화질|스캔본?|복사본|copy|개정\s*증보판|개정판|증보판|최신판|전면\s*개정판|양장본?|무삭제판?)|(?<=\s)(?:개정|증보|제)\s*\d{1,2}\s*판|(?<=\s)\d{1,2}판|(?<=\s)\d{1,2}(?:st|nd|rd|th)\s+edition)$", RegexOptions.IgnoreCase)]
    private static partial Regex NoiseAtEnd();

    // "01. 제목", "01 제목", "1) 제목", "제1권 제목"
    [GeneratedRegex(@"^(?:제\s*)?(?<n>\d{1,3})(?:권\s*[.)\-]?\s+|\s*[.)]\s*(?=\D))|^(?<n>0\d{1,2})[\s\-]+")]
    private static partial Regex LeadingNumber();

    [GeneratedRegex(@"(?<![\d.])(?<a>\d{1,3})\s*[-~]\s*(?<b>\d{1,4})(?![\d.])")]
    private static partial Regex SpacedRange();

    [GeneratedRegex(@"\s+-+\s*|\s*-+\s+|\s*\|\s*")]
    private static partial Regex SpacedDash();

    [GeneratedRegex(@"\s@(?<name>[^@\d]{2,30})$")]
    private static partial Regex AtAuthor();

    [GeneratedRegex(@"(?<=[\s가-힣])(?<a>\d{1,3})\s*[,&]\s*(?<b>\d{1,3})(?=권?$)")]
    private static partial Regex TwoVolumes();

    [GeneratedRegex(@"^(?<title>.+?)\s+by\s+(?<name>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ByAuthor();

    [GeneratedRegex(@"^(?<name>.+?)\s*(?:지음|지은이|\s저|\s글|\s씀|저자|평역|편저|엮음|글\s*그림|作|著)$")]
    private static partial Regex AuthorSuffix();

    [GeneratedRegex(@"(?:(?<=[\s\-,\d권화])|^)(?:외전|번외편?|특별편|side\s*story)\s*(?:제\s*)?(?:" + Range + @"\s*(?:권|화|편|부)?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Side();

    [GeneratedRegex(@"(?<![\d.])(?:제\s*)?(?<n>\d{1,2})\s*부(?![가-힣])|(?:시즌|(?<![a-z])(?:season|part))\s*(?<n>\d{1,2})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Part();

    [GeneratedRegex(@"(?:총|(?<=\s|^)전)\s*(?<total>\d{1,3})\s*권(?![가-힣])"
        + @"|(?<![\d.])(?:제\s*)?" + Range + @"\s*(?:권|巻|卷|券)(?![가-힣])"
        + @"|(?<![\d.])(?:제\s*)?" + Range + @"\s*(?:화|회|호|집)$"
        + @"|(?<![\d.])제\s*" + Range + @"\s*편$"
        + @"|(?:(?<![a-z])(?:vol(?:ume)?s?\.?|book|no\.?|ep\.?|v\.?)|\#)\s*" + Range + @"(?![\d.a-z가-힣])", RegexOptions.IgnoreCase)]
    private static partial Regex Explicit();

    [GeneratedRegex(@"^" + Range + @"(?:권|화|회)?$")]
    private static partial Regex OnlyRange();

    [GeneratedRegex(@"(?<![\d\-.])(?<a>\d{1,4})\s*[-~]\s*(?<b>\d{1,4})$")]
    private static partial Regex BareRange();

    [GeneratedRegex(@"^(19|20)\d\d\s*[-~]")]
    private static partial Regex YearRange();

    [GeneratedRegex(@"^(?<title>.*[^\d\s].*?)(?<=[\s.,!?~가-힣]-?)(?<n>\d{1,4}(?:\.5)?)$|^(?<title>)(?<n>0\d{1,2})$")]
    private static partial Regex WeakNumber();

    [GeneratedRegex(@"^(?<title>.*[가-힣])\s+(?<r>[IVX]{1,4})$|^(?<title>.*\S)\s+(?<r>II|III|IV|VI{1,3}|IX|XI{1,2})$")]
    private static partial Regex Roman();

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex WholeNumber();

    [GeneratedRegex(@"^(?<title>.*\p{L}.*?)[\s\-]*\d{4,}$")]
    private static partial Regex LargeNumber();

    private const string Products = @"파이썬|자바|자바스크립트|타입스크립트|코틀린|스위프트|루비|스프링|스프링\s*부트|장고|유니티|언리얼(?:\s*엔진)?|윈도우즈?|오피스|엑셀|포토샵|일러스트레이터|안드로이드|아이폰|갤럭시|오라클|리눅스|우분투|앵귤러|뷰|리액트|"
        + @"python|java|javascript|typescript|kotlin|swift|ruby|rails|php|perl|scala|html|css|c\+\+|c\#|\.net|spring|spring\s*boot|django|unity|unreal(?:\s*engine)?|windows|office|excel|photoshop|android|ios|iphone|galaxy|oracle|mysql|postgresql|linux|ubuntu|angular|vue|react|web|http|usb|mp|chatgpt|gpt";

    [GeneratedRegex(@"(?:^|[\s\-])(?:" + Products + @")$", RegexOptions.IgnoreCase)]
    private static partial Regex Product();

    [GeneratedRegex(@"(?:^|[\s\-])(?:" + Products + @")[\s\-]*\d+(?:\.\d+)*$", RegexOptions.IgnoreCase)]
    private static partial Regex ProductWithNumber();
}
