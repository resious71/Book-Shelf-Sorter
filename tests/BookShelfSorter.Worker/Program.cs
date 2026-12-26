using System.Diagnostics;
using BookShelfSorter.Core.Execution;

// 테스트에서 작업을 실행하다가 정한 단계에서 자신을 강제로 끝낸다. 정리 코드는 실행되지 않는다.
// 인자: 설정 폴더, 작업 번호, run|undo, 단계, 몇 번째, 복사 강제 여부
var stageCount = 0;
var options = new WorkOptions
{
    AlwaysCopy = bool.Parse(args[5]),
    Recycle = File.Delete, // 테스트 파일을 사용자의 휴지통에 넣지 않는다.
    Checkpoint = (stage, _) =>
    {
        if (stage == args[3] && ++stageCount == int.Parse(args[4])) Process.GetCurrentProcess().Kill();
    },
};
var runner = new WorkRunner(args[0], options);
var id = long.Parse(args[1]);
if (args[2] == "undo") runner.Undo(id, new RunControl(), null);
else runner.Run(id, new RunControl(), null);
