using System;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>只认游戏本次版本的容量提示原文。未知、续关、消耗、编队超限均不确认。</summary>
    public static class CapacityWarning
    {
        public static readonly ApiGroup Api = new ApiGroup("出击容量提示");
        static readonly GameMethod message = Api.Type("Configs").Method("getMessageStr", typeof(string));

        static string Text(string code) => message.Call<string>(null, "P_QUESTTOP_MSG_BATTLE_READY_ERROR_" + code);

        public static bool Known(Component body)
        {
            if (!Windows.Dialog.Is(body) || Windows.Buttons(body).Count != 2) return false;
            var actual = Windows.Text(body);
            var notes = new[] { Text("CUBE"), Text("MEMOCA"), Text("GOLDANIMA") };
            var end = Text("DESC");
            if (string.IsNullOrWhiteSpace(end) || notes.Any(string.IsNullOrWhiteSpace)) return false;
            for (int mask = 1; mask < 8; mask++)
            {
                var lines = notes.Where((s, i) => (mask & (1 << i)) != 0).Concat(new[] { end });
                if (string.Join(" ", lines).Replace("\n", " ") == actual) return true;
            }
            return false;
        }
    }
}
