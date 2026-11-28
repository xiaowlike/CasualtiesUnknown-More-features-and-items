using UCContentPack.Behaviors;

namespace UCContentPack
{
    public static class ContentExtensions
    {
        public static void AddBathRate(string liquidId, float cleanlinessPerSecond) =>
            BathFeature.AddLiquidRate(liquidId, cleanlinessPerSecond);

        public static void AddTestCrateLiquid(string liquidId) => ExpBoxItems.AddSample(liquidId);
    }
}
