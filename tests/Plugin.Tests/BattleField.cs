using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant.Tests
{
    sealed class BattleField
    {
        public double Now;
        public object Fight;
        public bool Act = true, Hold, Daily, Click, Press, Ok = true;
        public long? Gem = 100;
        public TaskEnd Trouble;
        public int Turns, Cleaned, Looks, Asked;
        public readonly BattleAssist Assist;

        public BattleField()
        {
            Assist = new BattleAssist
            {
                Battle = () => Fight,
                Supported = () => { Asked++; return Ok; },
                CanAct = () => Act,
                Held = () => { Looks++; return Hold; },
                Turns = Turn,
                Trouble = () => Trouble,
                ReadGem = () => Gem,
                Cleanup = () => Cleaned++,
            };
        }

        public IEnumerator Turn(int n) { Turns++; yield return 1f; }

        public void Run(double seconds)
        {
            for (var end = Now + seconds; Now < end - 0.001;)
            {
                Now += 0.02;
                Assist.Tick(Now, Daily, Press, Click);
                Press = Click = false;
            }
        }

        public string State => Assist.State.ToString();
        public string Hint => Assist.Hint(Now);
    }
}
