using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher
{
    public sealed class TaskInfo
    {
        public string Id, Name, Desc = "";
        public bool DefaultOn = true;

        public static TaskInfo From(object o) => new TaskInfo { Id = o.Text("id"), Name = o.Text("name"), Desc = o.Text("desc"), DefaultOn = o.Flag("defaultOn", true) };
        public object ToJson() => new Dictionary<string, object> { ["id"] = Id, ["name"] = Name, ["desc"] = Desc, ["defaultOn"] = DefaultOn };
    }
}
