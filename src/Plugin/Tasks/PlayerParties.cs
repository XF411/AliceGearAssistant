using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>玩家的编队，只读。</summary>
    public sealed class PlayerParties
    {
        public static readonly ApiGroup Api = new ApiGroup("编队");
        static readonly GameType User = Api.Type("UserStatus");
        static readonly GameMember user = User.Singleton();
        static readonly GameMember setting = User.Member("partySetting");
        static readonly GameMember groups = Api.Type("UserData.PlayerParty").Member("parties");
        static readonly GameMember units = Api.Type("UserData.Party").Member("Units");
        static readonly GameMember character = Api.Type("UserData.Unit").Member("Character");
        static readonly GameType Chara = Api.Type("UserData.Chara");
        static readonly GameMember actress = Chara.Member("ActressId");
        static readonly GameMember melee = Chara.Member("WepShort");
        static readonly GameMember shot = Chara.Member("WepLong");
        static readonly GameMember weaponId = Api.Type("UserData.Wep").Member("Id");
        static readonly GameType WeaponTable = Api.Type("Weapon_BaseTableAccessor");
        static readonly GameMember weaponTable = WeaponTable.Table();
        static readonly GameMethod weaponType = WeaponTable.Method("getType", typeof(uint));
        static readonly GameType Editor = Api.Type("Pages.Frame.PartyTop.PartyEditManager");
        static readonly GameMember editor = Editor.Singleton();
        static readonly GameMember shown = Editor.Member("showingNormalPartyIdx");
        static readonly GameMethod hash = Api.Type("StrId").Method("cnv", typeof(string));

        /// <summary>队里有的：武器写成“1/3”（近战或射击/种类），角色写成 ID。</summary>
        public HashSet<string> Has = new HashSet<string>();

        /// <summary>现在选中的编队序号，从 0 开始。</summary>
        public static int Current => shown.Get<int>(editor.Get());

        // 首次打开备战前编辑器可能还不存在。游戏初始页是 0，出发时必须再读已显示的实际队伍。
        public static int InitialIndex => shown.Get(editor.Get()) is int index ? index : 0;

        public bool Meets(DailyMission m) => m.Type == DailyMission.Kind.Weapon
            ? m.Args.Length == 2 && Has.Contains(m.Args[0] + "/" + m.Args[1])
            : m.NeedsActress && m.Args.Length > 0 && Has.Contains(hash.Call<uint>(null, m.Args[0]).ToString());

        /// <summary>能完成最多任务的编队；一样多时优先现在这个。空编队不算。</summary>
        public static int Best(IList<PlayerParties> parties, List<DailyMission> missions, int current)
        {
            int Score(int i) => parties[i].Has.Count == 0 ? -1 : missions.Count(parties[i].Meets);
            var best = current;
            for (var i = 0; i < parties.Count; i++) if (Score(i) > Score(best)) best = i;
            return best;
        }

        public static List<PlayerParties> All()
        {
            foreach (DictionaryEntry group in groups.Get<IDictionary>(setting.Get(user.Get())))
                if (group.Key.ToString() == "Normal" && group.Value is IDictionary all)
                {
                    // 选择按钮用游戏原始下标，不可把缺页压缩成前一队。
                    var keys = all.Keys.Cast<int>().OrderBy(i => i).ToList();
                    if (!keys.SequenceEqual(Enumerable.Range(0, keys.Count))) throw TaskEnd.Blocked("编队页码不连续，未换队");
                    return keys.Select(i => Read(all[i])).ToList();
                }
            throw TaskEnd.Failed("读不到编队");
        }

        static PlayerParties Read(object party)
        {
            var result = new PlayerParties();
            foreach (var unit in units.Get<IDictionary>(party).Values)
            {
                var c = unit == null ? null : character.Get(unit);
                if (c == null) continue;
                result.Has.Add(actress.Get<uint>(c).ToString());
                AddWeapon("1", melee.Get(c));
                AddWeapon("2", shot.Get(c));
            }
            return result;

            void AddWeapon(string slot, object weapon)
            {
                if (weapon != null) result.Has.Add(slot + "/" + weaponType.Call<byte>(weaponTable.Get(), weaponId.Get<uint>(weapon)));
            }
        }
    }
}
