# 怎么写一个任务

在 `src/Plugin/Tasks/` 加一个文件，写一个 `DailyTask` 子类就行，会自动登记，不用改别处。照着 `InboxTask.cs` 抄最快。

```csharp
public sealed class ExampleTask : DailyTask
{
    // 用到的游戏类和成员都先声明，启动时自动检查；缺了这个任务会停用并写明缺什么
    static readonly ApiGroup api = new ApiGroup("示例窗");
    static readonly GameType Window = api.Type("Common.ExampleWin.Body");
    static readonly GameMember submit = Window.Member("submitBtn_");   // 字段或属性，含基类私有的
    static readonly GameMember count = Window.Member("RemainCount");

    public override string Id => "example";
    public override string Name => "示例";
    public override string Desc => "一句话说明做什么。";
    public override ApiGroup[] Needs => new[] { api };

    public override IEnumerator Run(TaskContext ctx)
    {
        // 进来时已经在主页，没有弹窗，付费货币保护已经开着
        if (!GameState.Flag("example_unlock")) throw TaskEnd.Locked("还没解锁示例");
        if (!GameState.IsOpen("Item")) throw TaskEnd.Maintenance("示例维护中");

        ctx.Step("打开示例窗");
        yield return Ui.Click("打开示例窗", () => Home.Menu("tm_menu"), () => Windows.Has(Window));
        yield return Ui.WaitIdle();

        var before = count.Get<int>(Windows.Body(Window));
        if (before == 0) { yield return Windows.CloseAll(); ctx.Finish(Outcome.Nothing, "没有可换的"); yield break; }

        ctx.Step("提交");
        yield return Ui.Click("提交", () => submit.Get<Component>(Windows.Body(Window)), () => Windows.Has(Windows.Dialog));
        yield return Windows.Answer("提交", true);             // 只回答自己刚引出来的确认窗
        yield return Ui.Wait("数量减少", () => Windows.Body(Window) is Component w && count.Get<int>(w) < before);
        yield return Windows.CloseAll();
        ctx.Finish(Outcome.Done, "换了 1 次");                  // 确认生效了才报 Done
    }
}
```

## 常用的

| 想做的事 | 用什么 |
|---|---|
| 点按钮 | `Ui.Click(说明, 怎么找, 什么算成功)`。被挡住、在加载会自己等；没反应最多点 3 次 |
| 点会消耗东西的按钮 | 加 `once: true`，只点一次，没看到变化就报失败，不重发 |
| 长按按钮 | 加 `hold: 秒数`，要比按钮的 `longTapTime_` 长一点 |
| 点标签页、“点任意处” | `Ui.Tap(说明, 点哪块, 属于谁, 什么算成功)`。这些不是按钮，`Click` 点不了 |
| 滚动列表里的条目 | `ScrollList.Tap(说明, 哪个列表, 要哪一条, 什么算成功)`，会先滚到露出来。条目不是按钮，`Click` 点不了；全部数据用 `ScrollList.Items` |
| 战斗里点空白、拖动 | `Ui.TapPoint`、`Ui.Drag`。不确认效果，别用来点按钮 |
| 等待 | `Ui.Wait(等什么, 条件)`、`Ui.WaitIdle()`；固定时间写 `yield return 0.5f` |
| 看按钮灰没灰 | `Ui.Enabled(按钮)`。灰按钮 `Click` 会一直等到超时，点之前先看 |
| 窗口 | `Windows.Has / Body / Answer / CloseTop / CloseUntil / CloseAll` |
| 主页按钮 | `Home.Menu("tm_gacha")`、`Home.Header("missionBtn_")` |
| 状态 | `GameState.Flag / IsOpen / PageName / SubPage / ServerTime / Gem / BusyReason` |
| 每日任务进度 | `MissionWindow.Open()` 后 `MissionWindow.ReadDaily(ctx.Round)`；要知道做什么、差几次用 `DailyMission.From(...)` |
| 主线的部、章、关卡、结算页 | `Quest.Open / OpenPart / OpenChapter / Back / LeaveResult` |
| 战斗里能不能操作、出手一轮 | `GameState.Battle`、`Combat.CanAct / Held / Failed / Turn`。不要在战斗里用 `Ui.Find`，会卡 |
| 中途结束时要收拾的 | `ctx.Undo = () => 收尾协程`，做成了什么写进 `ctx.UndoNote`。最多 30 秒，期间不理会停止请求 |
| 主数据表 | `api.Type("Xxx_TableAccessor").Table()`，只读 |
| 新手引导 | `Guide.Active`、`Guide.Step()`。会推进教程，日常任务别用 |
| 选项 | `ctx.Option("名字", 默认值)` |
| 临时看一个字段 | `Peek.Get<int>(对象, "字段名")`，不进自检，对象没了会给 0，正式代码用 `ApiGroup` |

提前结束就 `throw TaskEnd.Blocked / Failed / Locked / Nothing / Maintenance("原因")`，从多深的地方抛都行。
重启游戏就能好的（卡在载入）用 `TaskEnd.NeedsRestart("原因")`，启动器会重开游戏从这一项接着跑。断线、维护的报错框由运行器统一看，任务里不用管。

## 规矩

1. 不看界面文字。只认 C# 类型、字段名、物体名、表里的 ID，装了汉化也要能跑。
2. 不直接调用游戏的方法去改状态或发请求（`onClick.Invoke()`、`forcePress()`、`transXxxPage()`、`Caller.api_…`）。这些会绕过遮挡、解锁和防重复点击。只用 `GameMember` 读数据，动作一律走 `Ui`。
3. “什么算成功”写窗口、页面或数据的变化，不写时间。
4. 取值的类型要和游戏里声明的一致（`long` 不能当 `int` 取），不一致会让任务停下并写明。
5. 每次都重新找对象：`() => submit.Get<Component>(Windows.Body(Window))`，不要存着跨页面用。对象没了时，取组件得到 null，取数字和布尔会让任务失败，所以条件里要先确认窗口还在。
6. 来历不明的对话框一律选否（`CloseAll` 就是这么做的）。
7. 会花付费货币的新窗口或按钮，加进 `Safety/SafetyRules.cs`，写确切的类名和字段名（启动时会核对）。余额一减少整轮会停，但那是最后一道，不能靠它。
8. 协程里 `yield return` 不能漏：`Ui.Click(...)` 单独写一行不会执行。循环里也要有等待，漏了不会卡死游戏，但会白占一帧几百步。
9. 件数变少不等于领到了那么多：领掉一条可能马上冒出下一档。要按 ID 比对领掉了哪几条。
10. 不要在 `try` 里 `yield` 之后靠 `catch` 接里层异常，C# 接不到；要收尾用 `finally`。

## 编译和测试

```
dotnet build src/Plugin -c Release
dotnet run --project tests/Plugin.Tests -c Release
```

游戏目录会从 DMM 客户端的配置里自动找，找不到就加 `/p:AgaGameDir=游戏目录`，或设环境变量 `AGA_GAME_DIR`。
测试加 `-- --game-types 目录`（目录里有能直接读取的 `Assembly-CSharp.dll`）会核对所有声明过的名字；没有这个文件就看游戏启动日志里的“自检”几行。
