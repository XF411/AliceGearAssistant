using System.Collections;

namespace AliceGearAssistant
{
    public sealed class AnalyzeLoopTask : DailyTask
    {
        public override string Id => "analyze_loop";
        public override string Name => "循环解析";
        public override string Desc => "等空槽，最多两小时，没贝壳就停";
        public override bool DefaultOn => false;
        public override int Order => 87;
        public override float TimeoutSeconds => 7500;
        public override ApiGroup[] Needs => new AnalyzeTask().Needs;
        public override IEnumerator Run(TaskContext ctx) => AnalyzeTask.Process(ctx, true);
    }
}
