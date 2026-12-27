using System;

namespace AliceGearAssistant
{
    /// <summary>用选拔页同一份库存同时核对选拔点和券。满额自动转券，余额减少不能直接算成损失。</summary>
    public sealed class ScoutBalance
    {
        public static readonly ApiGroup Api = new ApiGroup("选拔点和选拔券");
        static readonly GameType User = Api.Type("UserStatus");
        static readonly GameMember user = User.Singleton();
        static readonly GameMember resource = User.Member("resource");
        static readonly GameMember points = Api.Type("UserData.Resource").Member("GachaPt");
        static readonly GameMember items = User.Member("expItemStackList");
        static readonly GameMethod amount = Api.Type("UserData.ExpStackItems").Method("getAmount", typeof(uint));
        static readonly GameMethod hash = Api.Type("StrId").Method("cnv", typeof(string));

        public int Points;
        public long Tickets;

        public static ScoutBalance Read()
        {
            try
            {
                if (Api.Ok) return new ScoutBalance
                {
                    Points = points.Get<int>(resource.Get(user.Get())),
                    Tickets = amount.Call<long>(items.Get(user.Get()), hash.Call<uint>(null, "ticket_001_01")),
                };
            }
            catch (Exception e) { Log.Warn("选拔余额读取失败：" + e.Message); }
            return null;
        }

        public static string Compare(ScoutBalance before, ScoutBalance after) =>
            after == null ? "选拔余额待核对" : before == null ? $"现有选拔点 {after.Points}，选拔券 {after.Tickets}"
            : $"选拔点 {before.Points} → {after.Points}，选拔券 {before.Tickets} → {after.Tickets}";
    }
}
