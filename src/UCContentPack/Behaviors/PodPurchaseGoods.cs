using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal static class PodPurchaseGoods
    {
        private static readonly string[][] Pools =
        {
            new[]
            {
                // Experiment: salvage, workshop supplies, and everyday pod gear.
                "bundleofwires", "lcdscreen", "lightbulb", "smallbattery", "mediumbattery", "largebattery",
                "handcrank", "emergencylight", "flashlight", "headlamp", "lantern", "lighter",
                "scrapcube", "scrappanel", "scraptube", "flexiglass", "plasticchunk", "processedcopper",
                "titaniumrod", "titaniumsheet", "nails", "canvas", "woodcube", "woodpanel", "rope", "string",
                "wrench", "makeshiftwrench", "toolbox", "scaffoldingpack", "drillrepairkit", "shovel",
                "pickaxe", "sledgehammer", "trowel", "woodpickaxe", "woodshovel", "rake",
                "materialpouch", "pouch", "plasticbag", "smallpack", "duffelbag", "belt",
                "dustmask", "safetyglasses", "kneepads", "earmuffs", "latexgloves",
                "sleepingbag", "watch", "mp3player", "plushie", "spraybottle",
                "ucb_battery_transfer_clip", "ucb_tool_tether", "uca_boomerang_wood", "ucb_waistbag",
            },
            new[]
            {
                // Milky: water gear, exploration instruments, first aid, and compact defense.
                "waterbottle", "waterjug", "canteen", "liquidpouch", "filterstraw", "scubadivinggear",
                "spacedrain", "liquidcentrifuge", "autopump", "oxygencrystalshard", "aquapple", "mushpear",
                "rangefinder", "terrainscanner", "geigercounter", "autozoomgoggles", "headlamp",
                "climbingrope", "climbingclaws", "lockpickingkit", "handcrank", "mediumbattery", "smallbattery",
                "bandage", "adhesivebandage", "alginate", "analgesicgauze", "medicalsuture", "tourniquet",
                "sterilizedbandage", "splint", "tweezers", "woundglue", "disinfectant", "icepack", "chestdrain",
                "saline", "ringersolution", "medkit", "antibiotics", "antirad",
                "flimsyknife", "machete", "pistol", "smallmagazine", "9mmround", "bandolier", "claws",
                "bellyarmor", "bikehelmet", "legpouch", "paprikash",
                "uca_signal_locator", "uca_boomerang_copper", "uca_boomerang_iron",
            },
            new[]
            {
                // Dune: meat and substantial meals alongside portable snacks and drinks.
                "animalflesh", "blobflesh", "fleshchunk", "steak", "pemmican", "bucketofchicken", "burger",
                "paprikash", "pizzaslice", "nondescriptcan", "dogfood", "nutrientbar", "bread", "pancake",
                "foliagemeal", "bowlofcereal", "cereal", "chips", "popcorn", "cookies", "cake", "banana",
                "candybar", "chocolatebar", "hardcandy", "aquapple", "mushpear", "geofruit", "popfruit",
                "stonefruitopen", "cactusflesh", "bunchunk", "soup", "milk", "chocolatemilk", "applejuice",
                "sodabottle", "sodacan", "lemonade", "icetea",
                "uca_roast_animalflesh", "uca_roast_blobflesh", "uca_roast_experimentflesh", "ucb_griddle_flatbread",
            },
        };

        private static readonly string[] LegacyGoods = { "bundleofwires", "bandage", "animalflesh" };

        internal static bool HasPool(int character) => character >= 0 && character < Pools.Length;

        internal static string Legacy(int character) => HasPool(character) ? LegacyGoods[character] : null;

        internal static string Pick(int character)
        {
            if (!HasPool(character) || Item.GlobalItems == null) return null;
            var pool = Pools[character];
            // Reservoir sampling keeps all registered choices equally likely if optional goods are missing.
            string selected = null;
            int count = 0;
            foreach (string id in pool)
            {
                if (IsRegistered(id) && Random.Range(0, ++count) == 0) selected = id;
            }
            return selected;
        }

        internal static bool IsRegistered(string id) =>
            id != null && Item.GlobalItems != null && Item.GlobalItems.TryGetValue(id, out var info) && info != null;
    }
}
