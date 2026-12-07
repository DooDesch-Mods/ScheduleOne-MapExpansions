using DooDesch.Compat;

namespace MapExpansions.Source
{
    /// <summary>
    /// Names the game stores differently per version, read and written by member name at runtime so one DLL serves both.
    /// 0.4.7 keeps a region's, property's and building's name as a plain string; 0.4.8 keeps it in a LocalizableString
    /// (_localizedName) and its getters read only that. A name this mod sets must land in the LocalizableString there, or
    /// the game shows nothing. 0.4.8 also stores an NPC's first and last name as LocalizedStrings.
    /// </summary>
    internal static class NameCompat
    {
        private const string LocalizableTypeName = "Il2CppScheduleOne.Core.Localization.LocalizableString";

        /// <summary>Sets the display name of a MapRegionData.</summary>
        public static void SetRegionName(object region, string name) => SetName(region, name, "Name", "region");

        /// <summary>Sets the display name of a Property.</summary>
        public static void SetPropertyName(object property, string name) => SetName(property, name, "propertyName", "property");

        /// <summary>Sets the display name of an NPCEnterableBuilding.</summary>
        public static void SetBuildingName(object building, string name) => SetName(building, name, "BuildingName", "building");

        /// <summary>The display name of an NPCEnterableBuilding, empty when it has none.</summary>
        public static string BuildingName(object building) => GameCompat.Get<string>(building, "Name", "BuildingName") ?? string.Empty;

        /// <summary>0.4.7 only: a property's flag for the demo build, which 0.4.8 dropped.</summary>
        public static void SetAvailableInDemo(object property, bool value)
        {
            if (GameCompat.Is048) return;
            GameCompat.Set(property, value, "AvailableInDemo");
        }

        /// <summary>
        /// The names a save approves so the save does not delete the files of this mod in its folder. 0.4.7 exposes the
        /// list as ApprovedBaseLevelPaths, 0.4.8 as _approvedBaseLevelPaths. False when the list is not there.
        /// </summary>
        public static bool Approve(object saveManager, string fileName)
        {
            var list = GameCompat.Get<object>(saveManager, "_approvedBaseLevelPaths", "ApprovedBaseLevelPaths");
            if (list == null) return false;
            GameCompat.Call(list, new[] { "Add" }, fileName);
            return true;
        }

        /// <summary>
        /// First and last name of a character's BasicInfo. 0.4.7 holds them as strings, 0.4.8 as LocalizedStrings that
        /// resolve to the game language.
        /// </summary>
        public static void ReadNames(object basicInfo, bool hasLast, out string first, out string last)
        {
            first = Read(basicInfo, "LocalizedFirstName", "FirstName");
            last = hasLast ? Read(basicInfo, "LocalizedLastName", "LastName") : string.Empty;
        }

        private static string Read(object basicInfo, string localized, string plain)
        {
            if (GameCompat.TryGet<object>(basicInfo, out var text, localized) && text != null)
            {
                var s = GameCompat.Call(text, new[] { "GetLocalizedString" }) as string;
                if (string.IsNullOrEmpty(s))
                    Core.Log.Warning($"names: {localized} resolved to no text; the character keeps an empty name");
                return s ?? string.Empty;
            }
            return GameCompat.Get<string>(basicInfo, plain) ?? string.Empty;
        }

        private static void SetName(object target, string name, string plain, string what)
        {
            if (target == null) { Core.Log.Warning($"names: no {what} to name '{name}'"); return; }
            bool ok;
            var type = GameCompat.FindType(LocalizableTypeName);
            if (type == null)
            {
                ok = GameCompat.Set(target, name, plain);
            }
            else
            {
                var value = NonLocalized(type, name);
                ok = value != null && GameCompat.Set(target, value, "_localizedName");
            }
            if (!ok) Core.Log.Error($"names: the {what} name '{name}' could not be set; the game shows it without a name");
        }

        /// <summary>A new LocalizableString holding plain text, so a name never reaches another object sharing the value.</summary>
        private static object NonLocalized(Type type, string text)
        {
            try
            {
                var value = Activator.CreateInstance(type);
                var mode = type.GetNestedType("EMode");
                GameCompat.Call(value, new[] { "SetNonLocalizedString" }, text);
                if (mode != null) GameCompat.Call(value, new[] { "SetMode" }, Enum.ToObject(mode, 0));
                return value;
            }
            catch (Exception e)
            {
                Core.Log.Error($"names: could not build a LocalizableString for '{text}': {e}");
                return null;
            }
        }
    }
}
