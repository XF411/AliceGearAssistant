using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>一条每日任务要做什么、还差多少。由任务窗读到的数据加主数据表得出。</summary>
    public sealed class DailyMission
    {
        public static readonly ApiGroup Api = new ApiGroup("每日任务表");

        static readonly GameType Table = Api.Type("Daily_MissionTableAccessor");
        static readonly GameMember table = Table.Table();
        static readonly GameMethod known = Table.Method("containsKeyHash", typeof(uint));
        static readonly GameMethod category = Table.Method("getCategory", typeof(uint));
        static readonly GameMethod arguments = Table.Method("getValue1", typeof(uint));

        /// <summary>种类，数字和主数据表一致。</summary>
        public enum Kind { Unknown = 0, Weapon = 10, Analyze = 30, Enhance = 40, Multi = 50, Actress = 60, Birthday = 70, Birthday2 = 71, Event = -1 }

        static readonly string[][] weapons = { new[] { "双手剑", "锤", "长枪", "单手剑" }, new[] { "步枪", "火箭筒", "双枪", "狙击枪" } };

        public Kind Type;
        /// <summary>游戏里的说明，只给人看。</summary>
        public string Original = "";
        /// <summary>武器任务是 {1 近战或 2 射击, 武器种类 1～4}；角色任务是 {角色 ID}。</summary>
        public string[] Args = new string[0];
        public int Goal, Left;
        /// <summary>0 没达成，1 达成没领，2 已领。</summary>
        public int Status;

        public bool NeedsActress => Type == Kind.Actress || Type == Kind.Birthday || Type == Kind.Birthday2;

        /// <summary>靠出击和解析能做的，本程序会去做；其余的（强化、多人、活动、指定角色）要玩家自己决定。</summary>
        public bool Ours => Type == Kind.Weapon || Type == Kind.Analyze;

        /// <summary>给人看的说明。</summary>
        public string Text
        {
            get
            {
                switch (Type)
                {
                    case Kind.Weapon: return $"装备{WeaponName(Args)}通关 {Goal} 次";
                    case Kind.Analyze: return $"解析 {Goal} 个贝壳";
                    case Kind.Enhance: return $"强化装备 {Goal} 级";
                    case Kind.Multi: return $"多人任务 {Goal} 次";
                    case Kind.Actress: case Kind.Birthday: case Kind.Birthday2: return $"指定角色通关 {Goal} 次";
                    case Kind.Event: return "活动任务" + (Original == "" ? "" : $"「{Original}」");
                    default: return Original == "" ? "不认识的任务" : $"「{Original}」";
                }
            }
        }

        static string WeaponName(string[] args) =>
            args.Length == 2 && int.TryParse(args[0], out var slot) && int.TryParse(args[1], out var type) && slot >= 1 && slot <= 2 && type >= 1 && type <= 4
                ? weapons[slot - 1][type - 1] : "指定武器";

        /// <summary>rows 是 MissionWindow.ReadDaily 的结果。</summary>
        public static List<DailyMission> From(IEnumerable<object> rows) => rows.Cast<Dictionary<string, object>>().Select(row =>
        {
            var id = (uint)row["id"];
            var m = Create((long)row["goal"], (double)row["progress"], (int)row["status"]);
            m.Original = (string)row["text"];
            if ((string)row["type"] == "event") m.Type = Kind.Event;
            else if (known.Call<bool>(table.Get(), id))
            {
                var kind = (Kind)category.Call<int>(table.Get(), id);
                m.Type = Enum.IsDefined(typeof(Kind), kind) ? kind : Kind.Unknown;
                m.Args = arguments.Call<IEnumerable>(table.Get(), id).Cast<string>().ToArray();
            }
            return m;
        }).ToList();

        /// <summary>进度是千分比取整的（三分之一是 0.333），次数要四舍五入回来。</summary>
        public static DailyMission Create(long goal, double progress, int status) => new DailyMission
        {
            Goal = (int)goal, Status = status, Left = status != 0 ? 0 : (int)(goal - Math.Round(goal * progress)),
        };
    }
}
