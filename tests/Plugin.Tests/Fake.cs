using System;
using System.Collections;

namespace AliceGearAssistant.Tests
{
    sealed class Fake : DailyTask
    {
        readonly string id;
        readonly Func<TaskContext, IEnumerator> body;
        public bool Home, Required;
        public Fake(string id, Func<TaskContext, IEnumerator> body) { this.id = id; this.body = body; }
        public override string Id => id;
        public override string Name => "测试" + id;
        public override string Desc => "";
        public override bool StartsAtHome => Home;
        public override bool StopsRoundOnFailure => Required;
        public override float TimeoutSeconds => 10;
        public override IEnumerator Run(TaskContext ctx) => body(ctx);
    }
}
