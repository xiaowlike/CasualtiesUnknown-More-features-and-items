using System;
using CUCoreLib.Networking;
using HarmonyLib;

namespace UCContentPack.Behaviors
{
    internal static class TraderPresentation
    {
        private static readonly Action<Talker, string, bool> play = Bind<Action<Talker, string, bool>>(
            "Together.Talker_Talk_MultiplayerPatch", "ForceNoSpeechImpairment");
        private static readonly Action<TraderScript> publish = Bind<Action<TraderScript>>(
            "Together.TraderCommit", "Publish", new[] { typeof(TraderScript) });

        private static T Bind<T>(string typeName, string methodName, Type[] parameters = null) where T : Delegate
        {
            var type = MultiplayerApi.ResolveKrokMpType(typeName);
            var method = type == null ? null : AccessTools.Method(type, methodName, parameters);
            return method == null ? null : (T)method.CreateDelegate(typeof(T));
        }

        internal static void PublishTraderState(TraderScript trader) => publish?.Invoke(trader);

        internal static void SpeakTraderLine(TraderScript trader, string line)
        {
            if (trader == null || trader.talker == null) return;
            if (MultiplayerApi.IsRunning && play != null)
                play(trader.talker, line, true);
            else
                trader.talker.Talk(line, force: true, resetTalkTimer: true);
        }
    }
}
