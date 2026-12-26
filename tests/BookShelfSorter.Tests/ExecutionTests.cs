using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using BookShelfSorter.Core.Classification;
using BookShelfSorter.Core.Execution;
using BookShelfSorter.Core.Metadata;
using BookShelfSorter.Core.Models;
using BookShelfSorter.Core.Planning;
using BookShelfSorter.Core.Scanning;
using BookShelfSorter.Core.Series;
using BookShelfSorter.Core.Storage;

namespace BookShelfSorter.Tests;

/// <summary>실제 임시 폴더에서 옮기고 되돌린다. 모든 시험에서 파일이 사라지거나 덮어써지지 않는지 확인한다.</summary>
public sealed class ExecutionTests : IDisposable
{
    private const string Fantasy = "<dc:subject>판타지</dc:subject>";
    private readonly TempFolder _temp = new();
    private readonly CorrectionStore _corrections;

    public ExecutionTests()
    {
        _corrections = new CorrectionStore(_temp.At("data"));
        _temp.Folder("src");
        _temp.Folder("dst");
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_temp.Root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        _temp.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Epub(string path, string metadata = Fantasy, string body = "") => _temp.Write(path, SampleBooks.Epub(metadata, ("body.txt", path + body)));

    private static WorkOptions Options(bool copy = false) => new() { AlwaysCopy = copy, Recycle = File.Delete };

    private WorkRunner Runner(WorkOptions? options = null) => new(_temp.At("data"), options ?? Options());

    private async Task<MovePlan> Plan()
    {
        var scan = await new BookScanner(new MetadataService()).ScanAsync(new ScanOptions { Source = _temp.At("src") }, null, null, Ct);
        var library = TargetLibrary.Read(_temp.At("dst"), null, Ct);
        var items = scan.Books.Where(x => x.IncludedByDefault).Select(x => new BookItem(x)).ToList();
        var books = await new ClassificationService(_corrections, [new FileInfoStage()]).ClassifyAsync(items, new AppSettings(), null, Ct, library);
        return new MovePlanner(new ContentComparer()).Build(_temp.At("src"), library, books, [.. scan.Books.Where(x => !x.IncludedByDefault)], null, Ct);
    }

    private async Task<WorkJob> Execute(WorkOptions? options = null, bool copy = false, bool removeEmpty = false, RunControl? control = null)
    {
        var runner = Runner(options);
        return runner.Run(runner.Create(await Plan(), copy, removeEmpty), control ?? new RunControl(), null);
    }

    /// <summary>화면이 지금 옮기는 책을 따라갈 수 있게 시작과 결과를 차례로 알린다(R73).</summary>
    [Fact]
    public async Task Each_file_is_announced_when_it_starts_and_ends()
    {
        _temp.Write("src/하나.epub", SampleBooks.Epub("<dc:title>하나</dc:title>", ("a.txt", "1")));
        _temp.Write("src/둘.epub", SampleBooks.Epub("<dc:title>둘</dc:title>", ("a.txt", "2")));
        var runner = Runner();
        var seen = new List<(string, ItemState?)>();
        var job = runner.Run(runner.Create(await Plan(), false, false), new RunControl(), null, (path, state) => seen.Add((Path.GetFileName(path), state)));
        Assert.Equal(2, job.Done);
        Assert.Equal([null, ItemState.Done, null, ItemState.Done], seen.Select(x => x.Item2));
        Assert.Equal(seen[0].Item1, seen[1].Item1);
        Assert.Equal(["둘.epub", "하나.epub"], seen.Select(x => x.Item1).Distinct().Order());
    }

    private Dictionary<string, WorkItem> Items(long job) => Runner().Journal.Items(job).ToDictionary(x => x.FileName);

    /// <summary>폴더와 파일의 이름, 내용, 수정 시각.</summary>
    private List<string> State() => [.. new[] { "src", "dst" }.SelectMany(x => new DirectoryInfo(_temp.At(x)).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        .Select(x => Path.GetRelativePath(_temp.Root, x.FullName) + (x is FileInfo ? $"|{Hash(x.FullName)}|{File.GetLastWriteTimeUtc(x.FullName).Ticks}" : "")).Order(StringComparer.Ordinal)];

    private List<string> Contents() => [.. new[] { "src", "dst" }.SelectMany(x => Directory.EnumerateFiles(_temp.At(x), "*", SearchOption.AllDirectories)).Select(Hash).Order(StringComparer.Ordinal)];

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>파일이 하나도 사라지거나 늘거나 바뀌지 않았고, 기록이 가리키는 곳에 모두 있다.</summary>
    private void AssertNothingLost(List<string> before, long job)
    {
        Assert.Equal(before, Contents());
        Assert.All(Runner().Journal.Items(job), x => Assert.True(File.Exists(x.CurrentPath), $"{x.State} {x.CurrentPath}"));
        Assert.Empty(Directory.EnumerateFiles(_temp.Root, "*.bss-partial", SearchOption.AllDirectories));
    }

    /// <summary>시리즈, 기존 책 이동, 중복, 이름 충돌, 미분류, 손상 파일이 모두 있는 폴더.</summary>
    private void MakeLibrary()
    {
        Epub("src/받은 책/왕좌의 게임 2.epub");
        Epub("src/받은 책/왕좌의 게임 3.epub");
        Epub("src/받은 책/깊은/곳/책.epub", body: new string('가', 900_000));
        Epub("src/아무 정보 없음.epub", "");
        var original = Epub("src/원본.epub");
        _temp.Write("src/받은 책/원본 사본.epub", File.ReadAllBytes(original));
        _temp.Write("src/손상.pdf", []);
        _temp.Write("src/받은 책/메모.docx", [1, 2, 3]);
        _temp.Folder("src/원래 빈 폴더");
        Epub("dst/소설/판타지/왕좌의 게임 1.epub");
        Epub("dst/소설/판타지/기타/책.epub", body: "다른 내용");
    }

    // ── 이동, 복사, 되돌리기 ──

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Moves_everything_and_undo_restores_the_original_state(bool otherDrive)
    {
        MakeLibrary();
        var (state, contents) = (State(), Contents());
        var job = await Execute(Options(otherDrive), removeEmpty: true);

        Assert.Equal(JobState.Finished, job.State);
        AssertNothingLost(contents, job.Id);
        Assert.True(File.Exists(_temp.At("dst/소설/판타지/왕좌의 게임/왕좌의 게임 1.epub")));
        Assert.True(File.Exists(_temp.At("dst/소설/판타지/왕좌의 게임/왕좌의 게임 2.epub")));
        Assert.True(File.Exists(_temp.At("dst/소설/판타지/기타/책 [2].epub")));
        Assert.True(File.Exists(_temp.At("dst/미분류/아무 정보 없음.epub")));
        Assert.Single(Directory.GetFiles(_temp.At("dst/중복")));
        Assert.True(File.Exists(_temp.At("src/손상.pdf")));
        Assert.False(Directory.Exists(_temp.At("src/받은 책/깊은")));
        Assert.True(Directory.Exists(_temp.At("src/원래 빈 폴더")));
        Assert.True(File.Exists(_temp.At("src/받은 책/메모.docx")));

        var undone = Runner(Options(otherDrive)).Undo(job.Id, new RunControl(), null);
        Assert.Equal((JobState.Finished, 0), (undone.Undo, undone.Done - undone.Undone));
        Assert.Equal(state, State());
        AssertNothingLost(contents, job.Id);
        Assert.Null(Runner().Journal.FindUndoable());
    }

    [Fact]
    public async Task Copy_keeps_sources_skips_duplicates_and_undo_removes_only_copies()
    {
        MakeLibrary();
        var state = State();
        var sources = state.Where(x => x.StartsWith("src")).ToList();
        var job = await Execute(copy: true, removeEmpty: true);
        Assert.Equal(sources, State().Where(x => x.StartsWith("src")));
        Assert.False(Directory.Exists(_temp.At("dst/중복")));
        var duplicate = Runner().Journal.Items(job.Id).Single(x => x.Kind == MoveKind.Duplicate);
        Assert.Equal((ItemState.Skipped, ResultKind.Duplicate), (duplicate.State, WorkResults.KindOf(duplicate, job)));
        Assert.True(File.Exists(_temp.At("dst/소설/판타지/왕좌의 게임/왕좌의 게임 2.epub")));

        Runner().Undo(job.Id, new RunControl(), null);
        Assert.Equal(state, State());
    }

    [Fact]
    public async Task Undoing_a_copy_keeps_the_copy_when_the_original_is_gone_or_changed()
    {
        var gone = Epub("src/하나.epub");
        var changed = Epub("src/둘.epub");
        var job = await Execute(copy: true);
        File.Delete(gone);
        File.AppendAllText(changed, "더함");
        Runner().Undo(job.Id, new RunControl(), null);
        Assert.True(File.Exists(_temp.At("dst/소설/판타지/기타/하나.epub")));
        Assert.True(File.Exists(_temp.At("dst/소설/판타지/기타/둘.epub")));
        Assert.All(Items(job.Id).Values, x => Assert.Contains("남겨 둠", x.UndoNote));
    }

    [Fact]
    public async Task Undo_skips_changed_files_and_occupied_places_and_can_be_retried()
    {
        Epub("src/바뀜.epub");
        Epub("src/자리 없음.epub");
        Epub("src/정상.epub");
        var job = await Execute();
        File.AppendAllText(_temp.At("dst/소설/판타지/기타/바뀜.epub"), "더함");
        _temp.Write("src/자리 없음.epub", [9]);
        var before = Contents();

        var undone = Runner().Undo(job.Id, new RunControl(), null);
        Assert.Equal(1, undone.Undone);
        Assert.Equal(before, Contents());
        Assert.Equal([9], File.ReadAllBytes(_temp.At("src/자리 없음.epub")));
        Assert.Contains("바뀐", Items(job.Id)["바뀜.epub"].UndoNote);
        Assert.Contains("같은 이름", Items(job.Id)["자리 없음.epub"].UndoNote);

        File.Delete(_temp.At("src/자리 없음.epub"));
        Runner().Undo(Runner().Journal.FindUndoable()!.Id, new RunControl(), null);
        Assert.True(new FileInfo(_temp.At("src/자리 없음.epub")).Length > 1);
    }

    // ── 문제가 있는 파일 (R35, R37, R48) ──

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Problem_files_stay_and_the_rest_continue(bool otherDrive)
    {
        var used = Epub("src/사용 중.epub");
        var changed = Epub("src/바뀜.epub");
        var gone = Epub("src/사라짐.epub");
        Epub("src/자리 뺏김.epub");
        var cloud = Epub("src/클라우드.epub");
        Epub("src/정상.epub");
        var runner = Runner(Options(otherDrive));
        var id = runner.Create(await Plan(), false, false);
        File.AppendAllText(changed, "더함");
        File.Delete(gone);
        File.SetAttributes(cloud, FileAttributes.Offline);
        _temp.Write("dst/소설/판타지/기타/자리 뺏김.epub", [7]);
        var before = Contents();
        using (new FileStream(used, FileMode.Open, FileAccess.Read, FileShare.Read)) runner.Run(id, new RunControl(), null);

        Assert.Equal(before, Contents());
        var items = Items(id);
        Assert.Equal(ItemState.Done, items["정상.epub"].State);
        Assert.Equal((ItemState.Failed, true), (items["사용 중.epub"].State, items["사용 중.epub"].Note!.Contains("사용 중")));
        Assert.Equal(ItemState.Skipped, items["바뀜.epub"].State);
        Assert.Equal(ItemState.Failed, items["사라짐.epub"].State);
        Assert.Equal(ItemState.Failed, items["클라우드.epub"].State);
        Assert.Equal((ItemState.Failed, true), (items["자리 뺏김.epub"].State, items["자리 뺏김.epub"].Note!.Contains("같은 이름")));
        Assert.Equal([7], File.ReadAllBytes(_temp.At("dst/소설/판타지/기타/자리 뺏김.epub")));
        Assert.True(File.Exists(_temp.At("src/자리 뺏김.epub")));
    }

    [Fact]
    public async Task Not_enough_space_leaves_the_file_in_place()
    {
        Epub("src/큰 책.epub");
        var before = State();
        var job = await Execute(Options(true) with { FreeSpace = _ => 10 });
        Assert.Contains("공간 부족", Items(job.Id)["큰 책.epub"].Note);
        Assert.Equal(before, State());
    }

    [Fact]
    public async Task Corrupted_copy_is_thrown_away_and_the_original_stays()
    {
        Epub("src/책.epub");
        var before = State();
        var job = await Execute(Options(true) with
        {
            Checkpoint = (stage, partial) =>
            {
                if (stage != "copied") return;
                var bytes = File.ReadAllBytes(partial);
                bytes[^1] ^= 1;
                File.WriteAllBytes(partial, bytes);
            },
        });
        Assert.Contains("원본과 달라", Items(job.Id)["책.epub"].Note);
        Assert.Equal(before, State());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Long_paths_and_read_only_files_work(bool otherDrive)
    {
        var deep = "src/" + string.Join('/', Enumerable.Repeat(new string('긴', 60), 5));
        var name = new string('책', 180) + ".epub";
        File.SetAttributes(Epub($"{deep}/{name}"), FileAttributes.ReadOnly);
        var before = State();
        var job = await Execute(Options(otherDrive));
        var moved = _temp.At($"dst/소설/판타지/기타/{name}");
        Assert.True(File.Exists(moved), Items(job.Id)[name].Note);
        Assert.True(File.GetAttributes(moved).HasFlag(FileAttributes.ReadOnly));
        Runner(Options(otherDrive)).Undo(job.Id, new RunControl(), null);
        Assert.Equal(before, State());
    }

    // ── 중단과 재개 (R30, R40) ──

    [Theory]
    [InlineData("started", 3, false)]
    [InlineData("moved", 3, false)]
    [InlineData("started", 3, true)]
    [InlineData("copying", 3, true)]
    [InlineData("copied", 3, true)]
    [InlineData("renamed", 3, true)]
    [InlineData("deleted", 3, true)]
    public async Task Killed_run_and_killed_undo_can_be_continued(string stage, int count, bool otherDrive)
    {
        MakeLibrary();
        var (state, contents) = (State(), Contents());
        var runner = Runner(Options(otherDrive));
        var id = runner.Create(await Plan(), false, true);

        Kill(id, "run", stage, count, otherDrive);
        Assert.Equal(id, runner.Journal.FindUnfinished()?.Id);
        Assert.Contains(runner.Journal.Items(id), x => x.State == ItemState.Started);
        Assert.True(contents.ToHashSet().IsSubsetOf(Contents()));
        Assert.Throws<IOException>(() => runner.Create(new MovePlan(_temp.At("src"), _temp.At("dst"), [], new SpaceCheck(0, null)), false, false));

        var job = runner.Run(id, new RunControl(), null);
        Assert.Equal(JobState.Finished, job.State);
        Assert.DoesNotContain(runner.Journal.Items(id), x => x.State is ItemState.Started or ItemState.Pending or ItemState.NeedsCheck or ItemState.Failed);
        AssertNothingLost(contents, id);

        Kill(id, "undo", stage, count, otherDrive);
        Assert.Equal(id, runner.Journal.FindUnfinished()?.Id);
        Assert.True(contents.ToHashSet().IsSubsetOf(Contents()));
        runner.Undo(id, new RunControl(), null);
        Assert.Equal(state, State());
        AssertNothingLost(contents, id);
    }

    [Fact]
    public async Task Killed_copy_can_be_continued_or_given_up()
    {
        MakeLibrary();
        var state = State();
        var runner = Runner();
        var id = runner.Create(await Plan(), true, false);
        Kill(id, "run", "renamed", 2, false);
        var stop = new RunControl();
        stop.RequestStop(StopKind.Cancel);
        var job = runner.Run(id, stop, null);
        Assert.Equal(JobState.Cancelled, job.State);
        Assert.Contains(runner.Journal.Items(id), x => x.State == ItemState.NotRun);
        runner.Undo(id, new RunControl(), null);
        Assert.Equal(state, State());
    }

    private void Kill(long job, string action, string stage, int count, bool otherDrive)
    {
        var worker = Path.Combine(AppContext.BaseDirectory, "BookShelfSorter.Worker.exe");
        using var process = Process.Start(new ProcessStartInfo(worker, [_temp.At("data"), job.ToString(), action, stage, count.ToString(), otherDrive.ToString()]) { UseShellExecute = false })!;
        Assert.True(process.WaitForExit(30_000));
        Assert.Equal(-1, process.ExitCode); // 끝까지 갔으면 0이다.
    }

    [Fact]
    public async Task After_a_crash_different_files_on_both_sides_are_left_for_the_user()
    {
        Epub("src/책.epub");
        var runner = Runner();
        var id = runner.Create(await Plan(), false, false);
        Kill(id, "run", "started", 1, false);
        _temp.Write("dst/소설/판타지/기타/책.epub", [1, 2, 3]);
        var before = Contents();
        runner.Run(id, new RunControl(), null);
        Assert.Equal(ItemState.NeedsCheck, Items(id)["책.epub"].State);
        Assert.Equal(before, Contents());
    }

    [Fact]
    public async Task Cancel_and_suspend_stop_between_and_inside_files()
    {
        for (var i = 1; i <= 6; i++) Epub($"src/책{(char)('가' + i)}.epub", body: new string('나', 1000));
        var (state, contents) = (State(), Contents());
        var control = new RunControl();
        var seen = 0;
        var options = Options(true) with { Checkpoint = (stage, _) => { if (stage == "copying" && ++seen == 3) control.RequestStop(StopKind.Suspend); } };
        var job = await Execute(options, control: control);
        Assert.Equal((JobState.Running, 2), (job.State, job.Done)); // 복사하던 세 번째 파일은 버리고 원본을 그대로 둔다.
        AssertNothingLost(contents, job.Id);

        control = new RunControl();
        control.RequestStop(StopKind.Cancel);
        job = Runner().Run(job.Id, control, null);
        Assert.Equal(JobState.Cancelled, job.State);
        AssertNothingLost(contents, job.Id);
        Runner().Undo(job.Id, new RunControl(), null);
        Assert.Equal(state, State());
    }

    [Fact]
    public async Task Paused_run_does_nothing_until_resumed()
    {
        for (var i = 1; i <= 5; i++) Epub($"src/책{(char)('가' + i)}.epub");
        var control = new RunControl();
        var paused = new TaskCompletionSource();
        var seen = 0;
        var options = Options() with { Checkpoint = (stage, _) => { if (stage == "moved" && ++seen == 2) { control.Pause(); paused.SetResult(); } } };
        var plan = await Plan();
        var runner = Runner(options);
        var id = runner.Create(plan, false, false);
        var run = Task.Run(() => runner.Run(id, control, null), Ct);
        await paused.Task.WaitAsync(Ct);
        await Task.Delay(300, Ct);
        Assert.Equal(2, runner.Journal.Find(id)!.Done); // 기다리는 동안에도 기록은 저장되어 있다.
        Assert.True(runner.IsLocked());
        Assert.Throws<IOException>(() => Runner().Undo(id, new RunControl(), null));
        control.Resume();
        Assert.Equal(5, (await run).Done);
        Assert.False(runner.IsLocked());
    }

    // ── 기록 (R13, R32, R38) ──

    [Fact]
    public async Task Results_are_counted_in_books_and_exported()
    {
        MakeLibrary();
        Epub("src/다른 판/왕좌의 게임 2.epub", body: "다름");
        var job = await Execute();
        var items = Runner().Journal.Items(job.Id);
        var counts = WorkResults.Count(job, items).ToDictionary(x => x.Kind);
        Assert.Equal(1, counts[ResultKind.Unclassified].Files);
        Assert.Equal(1, counts[ResultKind.Duplicate].Files);
        Assert.Equal(1, counts[ResultKind.ShelfMove].Files);
        Assert.Equal(1, counts[ResultKind.Skipped].Files);
        Assert.Equal(counts[ResultKind.Shelved].Files - 1, counts[ResultKind.Shelved].Books); // 왕좌의 게임 2가 두 파일이다.
        using var stream = new MemoryStream();
        WorkCsv.Write(stream, job, items);
        var text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.StartsWith("\uFEFF결과,파일명", text);
        Assert.Contains(_temp.At("dst\\미분류\\아무 정보 없음.epub"), text);
        Assert.Equal(items.Count + 1, text.TrimEnd().Split('\n').Length);
    }

    [Fact]
    public async Task Manual_corrections_follow_the_moved_file_and_come_back()
    {
        var path = Epub("src/책.epub");
        var item = new BookItem((await Plan()).Moves.Single().File);
        _corrections.Save([item], null, "역사", "한국사");
        var job = await Execute();
        var moved = _temp.At(@"dst\역사\한국사\기타\책.epub");
        Assert.True(File.Exists(moved));
        var there = new BookItem(item.Book with { FullPath = moved });
        Assert.Equal("역사", _corrections.Find([there], Ct)[there].Genre);
        Runner().Undo(job.Id, new RunControl(), null);
        Assert.True(File.Exists(path));
        Assert.Equal("역사", _corrections.Find([item], Ct)[item].Genre);
    }

    [Fact]
    public async Task Overlapping_folders_and_paths_outside_the_plan_are_refused()
    {
        Epub("src/책.epub");
        var plan = await Plan();
        Assert.Throws<IOException>(() => Runner().Create(plan with { Target = _temp.At("src/안") }, false, false));
        Assert.Throws<InvalidOperationException>(() => Runner().Create(plan with { Moves = [plan.Moves[0] with { To = "..\\밖\\책.epub" }] }, false, false));
        Assert.Throws<InvalidOperationException>(() => Runner().Create(plan with { Source = _temp.Folder("other") }, false, false));
        Assert.Empty(Runner().Journal.List());
    }

    [Fact]
    public void Copying_needs_space_even_on_the_same_drive()
    {
        var file = new ScannedBook { FullPath = _temp.At("src/a.epub"), Extension = ".epub", Size = 100, LastWriteTimeUtc = default, Status = BookStatus.Ready };
        PlannedMove[] moves = [new(file, MoveKind.Shelve, "a", null, null), new(file, MoveKind.Duplicate, "b", null, null)];
        Assert.Equal(0, DiskSpace.Check(_temp.At("src"), _temp.At("dst"), moves, isCopy: false).Required);
        Assert.Equal(100, DiskSpace.Check(_temp.At("src"), _temp.At("dst"), moves, isCopy: true).Required);
    }

    [Fact]
    public void Sleep_can_be_blocked()
    {
        using var awake = new KeepAwake("시험");
        Assert.True(awake.IsActive);
    }
}
