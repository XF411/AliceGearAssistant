using System;
using System.Collections;
using System.Collections.Generic;

namespace AliceGearAssistant
{
    public sealed class TaskResult
    {
        public string Task, Detail;
        public Outcome Outcome;
        public DateTimeOffset StartedAt;
        public double Seconds;
        public bool Restart;

        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            ["task"] = Task,
            ["status"] = Outcome.ToString().ToLowerInvariant(),
            ["detail"] = Detail,
            ["startedAt"] = Clock.Iso(StartedAt),
            ["seconds"] = Math.Round(Seconds, 1),
            ["restart"] = Restart,
        };
    }
}
