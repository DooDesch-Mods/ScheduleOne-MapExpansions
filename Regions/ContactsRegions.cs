using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Map;
using Il2CppScheduleOne.UI.Phone.ContactsApp;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace MapExpansions.Regions
{
    /// <summary>
    /// Gives every expansion region a tab in the phone's contacts app, so its people get a place on the relationship
    /// map. A tab is a copy of the last vanilla tab, one step further along the row, with an empty page of its own.
    /// </summary>
    internal static class ContactsRegions
    {
        [HarmonyPatch(typeof(ContactsApp), "Start")]
        private static class StartPatch
        {
            private static void Prefix(ContactsApp __instance)
            {
                try
                {
                    Add(__instance);
                }
                catch (Exception e)
                {
                    Core.Log.Error($"contacts: adding the expansion regions failed; their people are not on the relationship map: {e}");
                }
            }
        }

        private static void Add(ContactsApp app)
        {
            if (RegionRegistry.All.Count == 0)
            {
                Core.Log.Msg("contacts: no expansion region; the contacts app keeps its tabs");
                return;
            }
            var old = app.RegionUIs;
            if (old == null || old.Length < 2)
            {
                Core.Log.Error($"contacts: the contacts app has {old?.Length ?? 0} region tabs; no expansion tab added");
                return;
            }
            var list = new List<ContactsApp.RegionUI>();
            for (int i = 0; i < old.Length; i++) list.Add(old[i]);

            foreach (var e in RegionRegistry.All)
            {
                if (list.Any(r => r.Region == e.Region))
                {
                    Core.Log.Warning($"contacts: region {(int)e.Region} already has a tab");
                    continue;
                }
                var last = list[list.Count - 1];
                var before = list[list.Count - 2];
                var step = last.Button.GetComponent<RectTransform>().anchoredPosition - before.Button.GetComponent<RectTransform>().anchoredPosition;

                var button = Object.Instantiate(last.Button.gameObject, last.Button.transform.parent).GetComponent<Button>();
                button.name = $"{e.Definition.Name} Button";
                button.onClick.RemoveAllListeners();
                var rect = button.GetComponent<RectTransform>();
                rect.anchoredPosition = last.Button.GetComponent<RectTransform>().anchoredPosition + step;
                int labels = 0;
                foreach (var t in button.GetComponentsInChildren<Text>(true)) { t.text = e.Definition.Name; labels++; }
                foreach (var t in button.GetComponentsInChildren<TMP_Text>(true))
                {
                    DropTranslation(t.gameObject);
                    t.text = e.Definition.Name;
                    labels++;
                }
                if (labels == 0) Core.Log.Warning($"contacts: the tab of region {(int)e.Region} has no label to name it '{e.Definition.Name}'");

                var ui = new ContactsApp.RegionUI
                {
                    Region = e.Region,
                    Button = button,
                    Container = EmptyLike(last.Container, $"{e.Definition.Name} Circles"),
                    ConnectionsContainer = EmptyLike(last.ConnectionsContainer, $"{e.Definition.Name} Connections"),
                };
                list.Add(ui);
                Core.Log.Msg($"contacts: region {(int)e.Region} '{e.Definition.Name}' has a tab at {rect.anchoredPosition} ({labels} labels)");
            }

            var arr = new Il2CppReferenceArray<ContactsApp.RegionUI>(list.Count);
            for (int i = 0; i < list.Count; i++) arr[i] = list[i];
            app.RegionUIs = arr;
            FitTabs(list);
        }

        /// <summary>
        /// The tab row gives every tab the same width, which is narrower than a long region name once there are more
        /// tabs than vanilla's. Each tab asks for the width of its name instead and the row shares out the rest, so the
        /// underline reaches equally far past every name. The lock sits just left of the name.
        /// </summary>
        private static void FitTabs(List<ContactsApp.RegionUI> tabs)
        {
            var measured = new List<string>();
            float names = 0f;
            foreach (var ui in tabs)
            {
                if (!Measure(ui.Button, out var name, out float width))
                {
                    Core.Log.Warning($"contacts: the tab of region {(int)ui.Region} has no label; the tabs keep their widths");
                    return;
                }
                names += width;
                measured.Add($"{name} {width:0}");

                var element = ui.Button.GetComponent<LayoutElement>() ?? ui.Button.gameObject.AddComponent<LayoutElement>();
                element.minWidth = 0f;
                element.flexibleWidth = 1f;
                // On 0.4.8 a tab lays out its lock and its name itself and asks for the width of both.
                if (ui.Button.GetComponent<HorizontalLayoutGroup>() != null) continue;
                element.preferredWidth = width;

                var locked = ui.Button.transform.Find("Locked");
                var icon = locked != null ? locked.GetComponent<RectTransform>() : null;
                if (icon != null) icon.anchoredPosition = new Vector2(-(width / 2f + icon.sizeDelta.x / 2f), icon.anchoredPosition.y);
                else Core.Log.Warning($"contacts: the tab of region {(int)ui.Region} has no lock icon to place");
            }

            var row = tabs[0].Button.transform.parent.GetComponent<RectTransform>();
            LayoutRebuilder.ForceRebuildLayoutImmediate(row);
            Core.Log.Msg($"contacts: tab row {row.rect.width:0} wide for names of {names:0} ({string.Join(", ", measured)})");
        }

        /// <summary>How far the underline reaches past a name on each side, at least.</summary>
        private const float Overhang = 12f;

        private static RectTransform _underline;
        private static float _underlineWidth;

        /// <summary>
        /// The line under the selected tab has one width for all of vanilla's names. A longer name gets a longer line;
        /// shorter names keep vanilla's.
        /// </summary>
        private static void FitUnderline(ContactsApp app, EMapRegion region)
        {
            if (RegionRegistry.All.Count == 0) return;
            var line = app.RegionSelectionIndicator;
            if (line == null)
            {
                Core.Log.Warning("contacts: no line under the selected tab to fit");
                return;
            }
            if (_underline != line)
            {
                _underline = line;
                _underlineWidth = line.sizeDelta.x;
            }
            foreach (var ui in app.RegionUIs)
            {
                if (ui.Region != region) continue;
                if (!Measure(ui.Button, out var name, out float nameWidth))
                {
                    Core.Log.Warning($"contacts: the tab of region {(int)region} has no label; the line under it keeps its width");
                    return;
                }
                float width = Mathf.Max(_underlineWidth, nameWidth + 2f * Overhang);
                line.sizeDelta = new Vector2(width, line.sizeDelta.y);
                Core.Log.Msg($"contacts: line under '{name}' is {width:0} wide, vanilla's is {_underlineWidth:0}");
                return;
            }
        }

        /// <summary>The name on a tab and its width on one line: legacy text on 0.4.7, TextMeshPro on 0.4.8.</summary>
        private static bool Measure(Button tab, out string name, out float width)
        {
            var legacy = tab.GetComponentInChildren<Text>(true);
            var tmp = legacy == null ? tab.GetComponentInChildren<TMP_Text>(true) : null;
            name = legacy != null ? legacy.text : tmp != null ? tmp.text : null;
            width = legacy != null ? legacy.preferredWidth : tmp != null ? tmp.GetPreferredValues(tmp.text ?? "").x : 0f;
            return legacy != null || tmp != null;
        }

        /// <summary>
        /// Takes the game's translation component off a copied label. On 0.4.8 it writes the original's words back when
        /// the label is switched on or the language changes.
        /// </summary>
        private static void DropTranslation(GameObject label)
        {
            foreach (var part in label.GetComponents<MonoBehaviour>())
                if (part != null && part.GetIl2CppType().Name.Contains("Localize")) Object.DestroyImmediate(part);
        }

        /// <summary>Our own copy of vanilla's "Region Unavailable" page, saying what opens an expansion region.</summary>
        private static GameObject _lockedPage;

        private static void HideLockedPage()
        {
            if (_lockedPage != null) _lockedPage.SetActive(false);
        }

        private static void ShowLockedPage(ContactsApp app, EMapRegion region)
        {
            app.RegionLocked_CartelInfluence.gameObject.SetActive(false);
            app.RegionLocked_Rank.gameObject.SetActive(false);
            app.RegionLocked_Unavailable.gameObject.SetActive(false);

            var source = app.RegionLocked_Unavailable.gameObject;
            // A fresh copy each time: a hint replaces the page's own words, which a region without a hint shows.
            if (_lockedPage != null) Object.Destroy(_lockedPage);
            _lockedPage = Object.Instantiate(source, source.transform.parent);
            _lockedPage.name = "Expansion Region Locked";

            // On 0.4.7 the page's own text is the line below its title, and the title is a child of that line. On 0.4.8
            // one TextMeshPro line holds both. With a hint, the hint is the whole page.
            var line = _lockedPage.GetComponentInChildren<Text>(true);
            var tmp = line == null ? _lockedPage.GetComponentInChildren<TMP_Text>(true) : null;
            string hint = null;
            try { hint = RegionRegistry.Get(region)?.Definition.LockedHint?.Invoke(); }
            catch (Exception e) { Core.Log.Error($"contacts: the locked hint of region {(int)region} failed: {e}"); }
            if (line != null)
            {
                line.supportRichText = true;
                line.text = hint ?? "";
                for (int i = 0; i < line.transform.childCount; i++)
                    line.transform.GetChild(i).gameObject.SetActive(hint == null);
            }
            else if (tmp != null)
            {
                if (hint != null)
                {
                    DropTranslation(tmp.gameObject);
                    tmp.richText = true;
                    tmp.text = hint;
                }
            }
            else Core.Log.Warning($"contacts: the locked page has no text line for the hint of region {(int)region}");
            _lockedPage.SetActive(true);
            Core.Log.Msg($"contacts: region {(int)region} is locked; the page says '{hint}'");
        }

#if DEBUG
        /// <summary><c>mxcontacts [region]</c>: the phone's contacts app on that region's tab.</summary>
        internal static void DevOpen(int region)
        {
            var phone = Il2CppScheduleOne.UI.Phone.Phone.Instance;
            var app = ContactsApp.Instance;
            if (phone == null || app == null)
            {
                Core.Log.Warning("mxcontacts: no phone or no contacts app; load a save first");
                return;
            }
            // Closes whatever app is open, as the home button does.
            phone.closeApps?.Invoke();
            app.SetOpen(true);
            app.SetSelectedRegion((EMapRegion)region, true);
        }
#endif

        /// <summary>An empty page laid out like the given one, beside it.</summary>
        private static RectTransform EmptyLike(RectTransform like, string name)
        {
            var go = new GameObject(name, Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
            var rect = go.GetComponent<RectTransform>();
            rect.SetParent(like.parent, false);
            rect.anchorMin = like.anchorMin;
            rect.anchorMax = like.anchorMax;
            rect.pivot = like.pivot;
            rect.anchoredPosition = like.anchoredPosition;
            rect.sizeDelta = like.sizeDelta;
            rect.localScale = like.localScale;
            rect.SetSiblingIndex(like.GetSiblingIndex() + 1);
            go.SetActive(false);
            return rect;
        }

        /// <summary>
        /// S1API places the circles of a region without native circles around the copied template, which can sit at
        /// the edge of the scroll area where the map cannot scroll far enough to show them. The page is moved so its
        /// people sit in the middle of what the map shows, then the first of them is selected, like the first contact of a
        /// vanilla region. Returns the number of circles on the page.
        /// </summary>
        private static int CentreAndSelect(ContactsApp app, ContactsApp.RegionUI ui)
        {
            var circles = ui.Container.GetComponentsInChildren<Il2CppScheduleOne.UI.Relations.RelationCircle>(true);
            if (circles.Length == 0)
            {
                Core.Log.Msg($"contacts: region {(int)ui.Region} has no people on its page yet");
                return 0;
            }

            var centroid = Vector3.zero;
            foreach (var c in circles) centroid += c.Rect.position;
            centroid /= circles.Length;
            var view = app.ScrollRect.viewport != null ? app.ScrollRect.viewport : app.ScrollRect.GetComponent<RectTransform>();
            var middle = view.TransformPoint(view.rect.center);
            var shift = ui.Container.parent.InverseTransformVector(middle - centroid);
            shift.z = 0f;
            if (shift.sqrMagnitude > 1f)
            {
                ui.Container.localPosition += shift;
                var lines = ui.ConnectionsContainer.parent.InverseTransformVector(middle - centroid);
                lines.z = 0f;
                ui.ConnectionsContainer.localPosition += lines;
                Core.Log.Msg($"contacts: region {(int)ui.Region} page moved by {shift} to the middle of the map");
            }

            // Vanilla's Select also zooms to the circle, and that zoom stops at the edge of the scroll area, which
            // pushes the rest of the page out of view. The page is already centred, so only the panel and the ring move.
            app.uiPanel.ResetSnappedItem();
            app.DetailPanel.Open(circles[0].AssignedNPC);
            app.SelectionIndicator.position = circles[0].Rect.position;
            return circles.Length;
        }

        /// <summary>
        /// Vanilla shows the cartel influence of a region and the unlock rule of the next one by number. An expansion
        /// region has neither, so its tab shows only its own people.
        /// </summary>
        [HarmonyPatch(typeof(ContactsApp), nameof(ContactsApp.SetSelectedRegion))]
        private static class SelectPatch
        {
            private static void Postfix(ContactsApp __instance, EMapRegion region) => FitUnderline(__instance, region);

            private static bool Prefix(ContactsApp __instance, EMapRegion region)
            {
                HideLockedPage();
                if (!RegionRegistry.IsOurs(region)) return true;
                try
                {
                    var map = Singleton<Map>.Instance;
                    var data = map.GetRegionData(region);
                    if (data == null)
                    {
                        Core.Log.Error($"contacts: region {(int)region} has no map data; vanilla selects it");
                        return true;
                    }
                    __instance.SelectedRegion = region;
                    __instance.uiPanel.LockMapInput = !data.IsUnlocked;
                    foreach (var ui in __instance.RegionUIs)
                    {
                        var other = map.GetRegionData(ui.Region);
                        ui.Container.gameObject.SetActive(ui.Region == region);
                        ui.ConnectionsContainer.gameObject.SetActive(ui.Region == region);
                        ui.Button.interactable = ui.Region != region;
                        var locked = ui.Button.transform.Find("Locked");
                        if (locked != null && other != null) locked.gameObject.SetActive(!other.IsUnlocked);
                    }
                    __instance.ScrollRect.vertical = data.IsUnlocked;
                    __instance.ScrollRect.horizontal = data.IsUnlocked;
                    __instance.ScrollRect.enabled = data.IsUnlocked;
                    __instance.LowerContainer.gameObject.SetActive(false);
                    __instance.HorizontalScrollbarRectTransform.anchoredPosition = new Vector2(0f, 7f);
                    __instance.RegionLockedContainer.gameObject.SetActive(!data.IsUnlocked);
                    if (!data.IsUnlocked) ShowLockedPage(__instance, region);
                    var ours = __instance.RegionUIs.FirstOrDefault(r => r.Region == region);
                    int circles = ours != null ? CentreAndSelect(__instance, ours) : 0;
                    Core.Log.Msg($"contacts: region {(int)region} '{data.Name}' selected ({circles} people)");
                    return false;
                }
                catch (Exception e)
                {
                    Core.Log.Error($"contacts: selecting region {(int)region} failed; vanilla selects it: {e}");
                    return true;
                }
            }
        }
    }
}
