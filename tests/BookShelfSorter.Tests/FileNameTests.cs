using BookShelfSorter.Core.Series;

namespace BookShelfSorter.Tests;

public sealed class FileNameTests
{
    /// <summary>파일명 → 제목 | 권수 | 저자. 없으면 빈칸.</summary>
    [Theory]
    [InlineData("왕좌의 게임 1", "왕좌의 게임", "1권", "")]
    [InlineData("왕좌의게임 02", "왕좌의게임", "2권", "")]
    [InlineData("왕좌의게임02", "왕좌의게임", "2권", "")]
    [InlineData("왕좌의 게임 1권", "왕좌의 게임", "1권", "")]
    [InlineData("왕좌의 게임 제1권", "왕좌의 게임", "1권", "")]
    [InlineData("왕좌의 게임 제 3 권", "왕좌의 게임", "3권", "")]
    [InlineData("왕좌의 게임 Vol.1", "왕좌의 게임", "1권", "")]
    [InlineData("왕좌의 게임 vol 12", "왕좌의 게임", "12권", "")]
    [InlineData("원피스 v03", "원피스", "3권", "")]
    [InlineData("원피스 #7", "원피스", "7권", "")]
    [InlineData("원피스 105", "원피스", "105권", "")]
    [InlineData("전지적 독자 시점 1-551 (완결+외전) @싱숑", "전지적 독자 시점", "1-551권", "싱숑")]
    [InlineData("태백산맥 1~10 조정래", "태백산맥", "1-10권", "조정래")]
    [InlineData("룬의 아이들 - 윈터러 1권", "룬의 아이들 - 윈터러", "1권", "")]
    [InlineData("영웅문 1부 사조영웅전 3", "영웅문", "1부 3권", "")]
    [InlineData("이상한 변호사 우영우 1,2", "이상한 변호사 우영우", "1-2권", "")]
    [InlineData("화산귀환 1-1500화 연재중", "화산귀환", "1-1500권", "")]
    [InlineData("한강 - 소년이 온다", "소년이 온다", "", "")]
    [InlineData("삼국지 1 (이문열 평역)", "삼국지", "1권", "이문열")]
    [InlineData("묵향-01", "묵향", "1권", "")]
    [InlineData("Animal Farm - Orwell, George", "Animal Farm", "", "")]
    [InlineData("왕좌의 게임 (2권)", "왕좌의 게임", "2권", "")]
    [InlineData("왕좌의 게임 (02)", "왕좌의 게임", "2권", "")]
    [InlineData("전쟁과 평화 상", "전쟁과 평화", "상", "")]
    [InlineData("전쟁과 평화(중)", "전쟁과 평화", "중", "")]
    [InlineData("전쟁과 평화_하", "전쟁과 평화", "하", "")]
    [InlineData("전쟁과 평화 하권", "전쟁과 평화", "하", "")]
    [InlineData("전쟁과 평화 (상,하)", "전쟁과 평화", "상-하", "")]
    [InlineData("삼체 1부", "삼체", "1부", "")]
    [InlineData("삼체 1부 삼체문제", "삼체", "1부", "")]
    [InlineData("묵향 2부 3권", "묵향", "2부 3권", "")]
    [InlineData("묵향 2부 03", "묵향", "2부 3권", "")]
    [InlineData("나 혼자만 레벨업 시즌2 5권", "나 혼자만 레벨업", "2부 5권", "")]
    [InlineData("왕좌의 게임 외전", "왕좌의 게임", "외전", "")]
    [InlineData("왕좌의 게임 외전 2", "왕좌의 게임", "외전 2", "")]
    [InlineData("왕좌의 게임 외전 1권", "왕좌의 게임", "외전 1", "")]
    [InlineData("왕좌의 게임 1-10(완결)", "왕좌의 게임", "1-10권", "")]
    [InlineData("왕좌의 게임 1~10권 완", "왕좌의 게임", "1-10권", "")]
    [InlineData("왕좌의 게임 01-10 完", "왕좌의 게임", "1-10권", "")]
    [InlineData("왕좌의 게임 1권-10권 (완결)", "왕좌의 게임", "1-10권", "")]
    [InlineData("왕좌의 게임 (1-10 완결)", "왕좌의 게임", "1-10권", "")]
    [InlineData("왕좌의 게임 전10권", "왕좌의 게임", "1-10권", "")]
    [InlineData("왕좌의 게임 (총 5권)", "왕좌의 게임", "1-5권", "")]
    [InlineData("전지적 독자 시점 1-551화 완결", "전지적 독자 시점", "1-551권", "")]
    [InlineData("달빛조각사 001-250 (완) 외전 포함", "달빛조각사", "1-250권", "")]
    [InlineData("달빛조각사 (완결)", "달빛조각사", "", "")]
    [InlineData("달빛 조각사 3.5권", "달빛 조각사", "3.5권", "")]
    [InlineData("01. 왕좌의 게임", "왕좌의 게임", "1권", "")]
    [InlineData("[01] 왕좌의 게임", "왕좌의 게임", "1권", "")]
    [InlineData("제1권 왕좌의 게임", "왕좌의 게임", "1권", "")]
    [InlineData("[조지 R.R. 마틴] 왕좌의 게임 1", "왕좌의 게임", "1권", "조지 R.R. 마틴")]
    [InlineData("[전동조] 묵향 12권", "묵향", "12권", "전동조")]
    [InlineData("묵향 12 - 전동조", "묵향", "12권", "전동조")]
    [InlineData("전동조 - 묵향 12", "묵향", "12권", "전동조")]
    [InlineData("묵향 12권 (전동조)", "묵향", "12권", "전동조")]
    [InlineData("묵향_12권_전동조", "묵향", "12권", "전동조")]
    [InlineData("묵향-전동조", "묵향", "", "전동조")]
    [InlineData("묵향 12권 전동조", "묵향", "12권", "전동조")]
    [InlineData("검은 꽃 - 김영하", "검은 꽃", "", "김영하")]
    [InlineData("김영하 - 검은 꽃", "검은 꽃", "", "김영하")]
    [InlineData("검은 꽃 - 김영하 지음", "검은 꽃", "", "김영하")]
    [InlineData("검은 꽃 (김영하, 이문열)", "검은 꽃", "", "김영하/이문열")]
    [InlineData("[판타지] 드래곤 라자 1 - 이영도 (완결)", "드래곤 라자", "1권", "이영도")]
    [InlineData("해리포터 5 - 불사조 기사단", "해리포터", "5권", "")]
    [InlineData("해리포터와 마법사의 돌 1권 [고화질]", "해리포터와 마법사의 돌", "1권", "")]
    [InlineData("파운데이션 II", "파운데이션", "2권", "")]
    [InlineData("파운데이션 Ⅲ", "파운데이션", "3권", "")]
    [InlineData("《토지》 1권", "토지", "1권", "")]
    [InlineData("토지 1 (개정판)", "토지", "1권", "")]
    [InlineData("토지 1권 (1)", "토지", "1권", "")]
    [InlineData("[토지] 1권", "토지", "1권", "")]
    [InlineData("토지 1권 [박경리] (2012)", "토지", "1권", "박경리")]
    [InlineData("미적분학 제3판", "미적분학", "", "")]
    [InlineData("7년의 밤", "7년의 밤", "", "")]
    [InlineData("82년생 김지영", "82년생 김지영", "", "")]
    [InlineData("3부작 이야기", "3부작 이야기", "", "")]
    [InlineData("한 권으로 읽는 조선왕조실록", "한 권으로 읽는 조선왕조실록", "", "")]
    [InlineData("1권으로 끝내는 영문법", "1권으로 끝내는 영문법", "", "")]
    [InlineData("2001 스페이스 오디세이", "2001 스페이스 오디세이", "", "")]
    [InlineData("트렌드 코리아 2024", "트렌드 코리아 2024", "", "")]
    [InlineData("Catch-22", "Catch-22", "", "")]
    [InlineData("A Game of Thrones, Book 1", "A Game of Thrones", "1권", "")]
    [InlineData("Dune - Volume 2", "Dune", "2권", "")]
    [InlineData("1984", "1984", "", "")]
    [InlineData("1984 - 조지 오웰", "1984", "", "")]
    [InlineData("파이썬 3", "파이썬 3", "", "")]
    [InlineData("Java 21", "Java 21", "", "")]
    [InlineData("데미안 (1)", "데미안", "", "")]
    public void Common_file_names(string name, string title, string volume, string authors)
    {
        var parsed = FileNameParser.Parse(name);
        Assert.Equal((title, volume, authors), (parsed.Title, parsed.Volume?.Text ?? "", string.Join('/', parsed.Authors)));
    }

    [Theory]
    [InlineData("1984", NumberDoubt.WholeTitle)]
    [InlineData("1984 - 조지 오웰", NumberDoubt.WholeTitle)]
    [InlineData("파이썬 3", NumberDoubt.Version)]
    [InlineData("혼자 공부하는 파이썬 3", NumberDoubt.Version)]
    [InlineData("윈도우 11", NumberDoubt.Version)]
    [InlineData("데미안 (1)", NumberDoubt.CopyNumber)]
    [InlineData("트렌드 코리아 2024", NumberDoubt.Year)]
    [InlineData("왕좌의 게임 1", NumberDoubt.None)]
    [InlineData("파이썬 3권", NumberDoubt.None)]
    [InlineData("토지 1권 (1)", NumberDoubt.None)]
    public void Ambiguous_numbers_are_not_volumes(string name, NumberDoubt doubt) => Assert.Equal(doubt, FileNameParser.Parse(name).Doubt);

    [Fact]
    public void Decomposed_hangul_from_mac_is_the_same_title() =>
        Assert.Equal("왕좌의 게임", FileNameParser.Parse("왕좌의 게임 1권".Normalize(System.Text.NormalizationForm.FormD)).Title);

    [Fact]
    public void Known_author_decides_the_order()
    {
        Assert.Equal("날개", FileNameParser.Parse("이상 - 날개", ["이상"]).Title);
        Assert.Equal("날개", FileNameParser.Parse("날개 - 이상", ["이상"]).Title);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("()")]
    [InlineData("---")]
    [InlineData("1권")]
    [InlineData("(완결)")]
    [InlineData("[[[")]
    [InlineData("_")]
    public void Strange_names_do_not_fail(string name) => Assert.NotNull(FileNameParser.Parse(name).Title);

    [Fact]
    public void Very_long_names_are_parsed_quickly()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var unit in new[] { "가 1-", "(가", "1권 ", "a.b ", "- ", "가나 다라 " })
            FileNameParser.Parse(string.Concat(Enumerable.Repeat(unit, 250 / unit.Length)));
        Assert.True(clock.ElapsedMilliseconds < 1500, $"{clock.ElapsedMilliseconds}ms");
    }
}
