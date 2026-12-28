using System.Collections;
using System.IO;

using static AliceGearAssistant.FakeGame.Program;

namespace AliceGearAssistant.FakeGame
{
    /// <summary>
    /// 常驻功能。开关、状态变化和说明都是插件里真正的代码，只有游戏的情况是假的，看同目录有没有这些文件：
    ///   hotkey 按了一次 Ctrl+F8　shell 有一个空槽，放完就删掉　fight 正在单人战斗　blocked 循环解析用不了，内容是原因
    /// 静音要碰真的窗口和声音，这里只有开关。
    /// </summary>
    sealed class FakeResident
    {
        readonly AnalyzeLoop analyze = new AnalyzeLoop
        {
            Unavailable = () => Read("blocked"),
            Look = () => new ShellStock { Shells = 3, Empty = Read("shell") == null ? 0 : 1, Wait = 2400 },
            Work = (ctx, leftOpen, closeOnly) => Place(ctx),
            ReadGem = () => 1500,
        };
        static readonly object battle = new object();
        readonly BattleAssist assist = new BattleAssist { Battle = () => Read("fight") == null ? null : battle, Turns = Turn, ReadGem = () => 1500 };
        public readonly Resident All;

        public FakeResident() => All = new Resident(analyze, assist);

        /// <summary>顺序和真插件一样：排在日常前面，每帧一次。</summary>
        public void Tick(bool dailyBusy)
        {
            analyze.Tick(Clock.Now, dailyBusy, false, false);
            assist.Tick(Clock.Now, dailyBusy, Take("hotkey"), false);
        }

        static IEnumerator Place(TaskContext ctx)
        {
            ctx.Step("解析 1 个贝壳");
            yield return 3f;
            Take("shell");
            ctx.Finish(Outcome.Done, "解析了 1 个；还有 2 个贝壳，4 个槽在充电");
        }

        static IEnumerator Turn(int number) { yield return 1f; }

        /// <summary>文件内容。没有，或者对方还没写完，是 null。</summary>
        static string Read(string name)
        {
            var path = Path.Combine(root, name);
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch (IOException) { return null; }
        }

        /// <summary>有就删掉，返回有没有。</summary>
        static bool Take(string name)
        {
            if (Read(name) == null) return false;
            File.Delete(Path.Combine(root, name));
            return true;
        }
    }
}
