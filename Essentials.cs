using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using System.Runtime.InteropServices;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

[assembly: AssemblyCompany("Sniccup")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Sniccup
{
    [BepInPlugin("sniccup.llama.essentials", "Modding Essentials", "1.0.0")]
    [BepInProcess("Wish Upon A Llama.exe")]
    public sealed partial class Essentials : BaseUnityPlugin
    {
        const int pageSize = 4;
        readonly List<KeyValuePair<string, string>> issues = new List<KeyValuePair<string, string>>();
        readonly HashSet<string> failed = new HashSet<string>();
        readonly List<PluginInfo> mods = new List<PluginInfo>();
        RectTransform canvas, sign, overlay, card;
        Image board, action;
        TMP_Text sample;
        Button launcher;
        int page;
        bool startupRead;
        bool notified;
        bool waitForNeutral;
        int issueReturnPage = -1;
        TMP_Text status;
        readonly HashSet<string> repeatedKeys = new HashSet<string>();
        ConfigEntry<bool> warnOnStartup;
        PluginInfo editing;
        int returnPage;
        readonly Dictionary<ConfigEntryBase, object> changes = new Dictionary<ConfigEntryBase, object>();
        float nextCheck;

        const int controlsSection = 7;
        static Essentials instance;
        readonly Harmony hooks = new Harmony("sniccup.llama.essentials");
        Component pauseMenu;
        Button controls;
        CanvasGroup hiddenMenu;
        float originalAlpha;
        bool originalRaycasts;
        bool modsSelected;
        Color headingColor;

        FieldInfo mainMenuField, sectionField;
        Component pendingPause;
        float retryAt, retryUntil;

        void HookPauseMenu()
        {
            var type = AccessTools.TypeByName("SettingsMenu");
            if (type != null)
            {
                mainMenuField = AccessTools.Field(type, "isMainMenu");
                sectionField = AccessTools.Field(type, "curSection");
            }
            if (mainMenuField == null || mainMenuField.IsStatic || mainMenuField.FieldType != typeof(bool) ||
                sectionField == null || sectionField.IsStatic || sectionField.FieldType != typeof(int))
            {
                Logger.LogWarning("SettingsMenu fields changed. Skipping the pause button.");
                return;
            }
            var open = new HarmonyMethod(typeof(Essentials), "AfterOpen");
            var input = new HarmonyMethod(typeof(Essentials), "BeforeInput");
            var move = new HarmonyMethod(typeof(Essentials), "AfterUp");
            var callback = new[] { typeof(InputAction.CallbackContext) };
            foreach (var name in new[] { "ClickDown", "ClickUp", "ClickLeft", "ClickRight", "Select", "Close", "Update", "Open", "OnEnable" })
            {
                bool attach = name == "Open" || name == "OnEnable";
                var args = name == "Update" || attach ? Type.EmptyTypes : callback;
                var method = AccessTools.DeclaredMethod(type, name, args);
                if (method == null || method.ReturnType != typeof(void))
                {
                    Logger.LogWarning("Skipping SettingsMenu." + name + ". Missing or changed signature.");
                    continue;
                }
                var prefix = attach ? null : input;
                var postfix = attach ? open : name == "ClickUp" ? move : null;
                TrySetup(() => hooks.Patch(method, prefix, postfix));
            }
        }

        static void AfterOpen(Component __instance)
        {
            var mod = instance;
            if (!mod || !__instance || __instance.gameObject.scene.name == "MainMenu") return;
            if ((bool)mod.mainMenuField.GetValue(__instance)) return;
            mod.modsSelected = false;
            if (mod.pauseMenu == __instance && mod.launcher) return;
            mod.pendingPause = __instance;
            mod.retryAt = 0;
            mod.retryUntil = Time.unscaledTime + 3f;
        }

        void TryAttachPause()
        {
            var menu = pendingPause;
            float now = Time.unscaledTime;
            if (now > retryUntil)
            {
                pendingPause = null;
                if (menu.gameObject.activeInHierarchy)
                    Logger.LogWarning("Pause controls unavailable. Will retry next time Settings opens.");
                return;
            }
            if (menu.gameObject.scene.name == "MainMenu" ||
                (bool)mainMenuField.GetValue(menu))
            {
                pendingPause = null;
                return;
            }
            retryAt = now + .1f;
            if (!menu.gameObject.activeInHierarchy) return;
            var root = menu.transform.parent as RectTransform;
            if (!root) return;
            if (root.Find("Sign/Setting"))
            {
                pendingPause = null;
                return;
            }
            var page = menu.transform.Find("SettingsPage");
            if (!page) return;
            if (page.Find("Mods")) { pendingPause = null; return; }
            var original = page.Find("Controls") as RectTransform;
            if (!original || original.rect.width <= 6 || original.rect.height <= 0) return;
            var caption = original.Find("ConfirmText");
            var text = caption ? caption.GetComponent<TMP_Text>() : null;
            var button = original.GetComponent<Button>();
            var background = original.GetComponent<Image>();
            if (!text || !button || !background || !LoadStyle(root)) return;

            pendingPause = null;
            float width = (original.rect.width - 6) / 2;
            float offset = (width + 6) / 2;
            var position = original.anchoredPosition;
            var rect = Box(page, "Mods", 0, 0, width, original.rect.height);
            rect.anchorMin = original.anchorMin;
            rect.anchorMax = original.anchorMax;
            rect.pivot = original.pivot;
            rect.localScale = original.localScale;
            rect.anchoredPosition = position + Vector2.right * offset;
            var image = Paint(rect, background);
            controls = button;
            pauseMenu = menu;
            sign = null;
            headingColor = text.color;
            launcher = rect.gameObject.AddComponent<Button>();
            launcher.targetGraphic = image;
            launcher.colors = controls.colors;
            launcher.navigation = new Navigation { mode = Navigation.Mode.None };
            launcher.onClick.AddListener(() => Show(false, 0));
            var label = Label(rect, "Mods", 0, 1, width - 4, original.rect.height, text.fontSize);
            label.font = text.font;
            label.fontSharedMaterial = text.fontSharedMaterial;
            label.fontStyle = text.fontStyle;
            label.color = text.color;
            original.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            original.anchoredPosition = position - Vector2.right * offset;
            Logger.LogInfo("Pause menu ready.");
        }

        // anchor to Controls since the game sometimes skips Save
        static bool BeforeInput(Component __instance, MethodBase __originalMethod)
        {
            var mod = instance;
            if (!mod || !mod.pauseMenu || mod.pauseMenu != __instance || !mod.launcher) return true;
            if (mod.overlay) return false;
            if (!mod.modsSelected && __originalMethod.Name == "Update") return true;
            if (!mod.launcher.gameObject.activeInHierarchy || !EventSystem.current) return true;
            var selected = EventSystem.current.currentSelectedGameObject;
            var name = __originalMethod.Name;
            if (mod.modsSelected && selected != mod.launcher.gameObject) mod.modsSelected = false;
            if (mod.modsSelected)
            {
                if (name == "Update") return false;
                if (name == "Select") { mod.Show(false, 0); return false; }
                if (name == "ClickRight") return false;
                mod.modsSelected = false;
                mod.controls.Select();
                return name != "ClickUp" && name != "ClickLeft";
            }
            if (selected == mod.controls.gameObject && (name == "ClickRight" || name == "ClickDown"))
            {
                mod.modsSelected = true;
                mod.launcher.Select();
                return false;
            }
            return true;
        }

        static void AfterUp(Component __instance, bool __runOriginal)
        {
            var mod = instance;
            if (!__runOriginal || !mod || !mod.pauseMenu || mod.pauseMenu != __instance || !mod.launcher || mod.overlay) return;
            if (EventSystem.current && EventSystem.current.currentSelectedGameObject == mod.controls.gameObject)
            {
                mod.modsSelected = true;
                mod.launcher.Select();
            }
        }

        bool LoadStyle(RectTransform root)
        {
            var notice = root.Find("Notification Background/Notification");
            if (!notice) return false;
            var cancel = notice.Find("Cancel");
            var label = notice.Find("Text");
            if (!cancel || !label) return false;
            var panel = notice.GetComponent<Image>();
            var button = cancel.GetComponent<Image>();
            var font = label.GetComponent<TMP_Text>();
            if (!panel || !button || !font) return false;
            board = panel;
            action = button;
            sample = font;
            canvas = root;
            return true;
        }

        void Awake()
        {
            warnOnStartup = Config.Bind("General", "Show startup warnings", true,
                "Show issues when the game starts.");
            SceneManager.sceneLoaded += OnScene;
            instance = this;
            TrySetup(HookMouseKeys);
            TrySetup(HookPauseMenu);
        }

        void TrySetup(Action setup)
        {
            try { setup(); }
            catch (Exception error) { Logger.LogError(error); }
        }

        void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnScene;
            ReleaseInput();
            instance = null;
            hooks.UnpatchSelf();
        }

        void OnScene(Scene scene, LoadSceneMode mode)
        {
            if (mode == LoadSceneMode.Single)
            {
                ReleaseInput();
                targets.Clear();
                changes.Clear();
                editing = null;
                issueReturnPage = -1;
                modsSelected = false;
            }
            if (scene.name != "MainMenu") return;
            pendingPause = null;
            pauseMenu = null;
            try
            {
                var root = scene.GetRootGameObjects().FirstOrDefault(o => o.name == "Canvas" && o.transform.Find("Sign/Setting"));
                if (!root || root.transform.Find("Sign/Mods")) return;
                canvas = (RectTransform)root.transform;
                sign = (RectTransform)canvas.Find("Sign");
                if (!LoadStyle(canvas)) { Logger.LogWarning("Missing main menu style."); return; }
                InstallButton();
                ReadStartup();
                Logger.LogInfo("Mods menu ready. Startup issues: " + issues.Count);
            }
            catch (Exception e)
            {
                Logger.LogError("Couldn't set up the Mods menu. " + e);
            }
        }

        void ReadStartup()
        {
            mods.Clear();
            mods.AddRange(Chainloader.PluginInfos.Values.OrderBy(p => p.Metadata.Name, StringComparer.OrdinalIgnoreCase));
            if (startupRead)
            {
                notified = true;
                return;
            }
            startupRead = true;
            foreach (var message in Chainloader.DependencyErrors) AddIssue("BepInEx", message);
            const string key = "sniccup.llama.startup";
            var take = AppDomain.CurrentDomain.GetData(key) as Func<KeyValuePair<string, string>[]>;
            if (take != null)
            {
                AppDomain.CurrentDomain.SetData(key, null);
                foreach (var pair in take()) AddIssue(pair.Key, pair.Value);
            }
            else Logger.LogWarning("Startup listener missing. Check BepInEx/patchers/Essentials.Startup.dll.");
            ReadUnityLog(Application.consoleLogPath);
        }

        void ReadUnityLog(string path)
        {
            const int maxLogBytes = 4 * 1024 * 1024; // first 4 MiB of Player.log
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                {
                    var markers = new string[mods.Count];
                    for (int i = 0; i < mods.Count; i++)
                    {
                        var plugin = mods[i].Instance;
                        if (plugin) markers[i] = " at " + plugin.GetType().FullName + ".";
                    }
                    string line;
                    bool exception = false;
                    while (stream.Position < maxLogBytes && (line = reader.ReadLine()) != null)
                    {
                        // Awake errors missing from the loader log
                        if (line.Contains("Exception:")) exception = true;
                        if (line.Length == 0) exception = false;
                        if (!exception || !line.Contains(" at ")) continue;
                        for (int i = 0; i < markers.Length; i++)
                        {
                            if (markers[i] == null || !line.Contains(markers[i])) continue;
                            var mod = mods[i];
                            if (failed.Add(mod.Metadata.GUID))
                                AddIssue(mod.Metadata.Name, "Startup error. See Player.log for details.");
                        }
                    }
                }
            }
            catch (IOException e) { Logger.LogWarning(e.Message); }
            catch (UnauthorizedAccessException e) { Logger.LogWarning(e.Message); }
        }

        void AddIssue(string source, string message)
        {
            var match = Regex.Match(message, @"Could not load \[(.+?)\] because it has missing dependencies: (.+)");
            if (match.Success)
            {
                foreach (string dependency in match.Groups[2].Value.Split(','))
                {
                    var issue = new KeyValuePair<string, string>(match.Groups[1].Value, "Needs " + dependency.Trim());
                    if (!issues.Contains(issue)) issues.Add(issue);
                }
                return;
            }
            var entry = new KeyValuePair<string, string>(source, message);
            if (message.Length > 0 && !issues.Contains(entry)) issues.Add(entry);
        }

        static RectTransform Box(Transform parent, string name, float x, float y, float width, float height)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
            return rect;
        }

        static Image Paint(RectTransform rect, Image original)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.sprite = original.sprite;
            image.type = original.type;
            image.color = original.color;
            image.pixelsPerUnitMultiplier = original.pixelsPerUnitMultiplier;
            return image;
        }

        TMP_Text Label(Transform parent, string value, float x, float y, float w, float h, float size,
            TextAlignmentOptions align = TextAlignmentOptions.Center)
        {
            var text = Box(parent, "Label", x, y, w, h).gameObject.AddComponent<TextMeshProUGUI>();
            text.font = sample.font;
            text.fontSharedMaterial = sample.fontSharedMaterial;
            text.color = sample.color;
            text.richText = false;
            text.fontSize = size;
            text.enableAutoSizing = true;
            text.fontSizeMax = size;
            text.fontSizeMin = Mathf.Min(14, size);
            text.alignment = align;
            text.overflowMode = TextOverflowModes.Ellipsis;
            text.raycastTarget = false;
            text.text = value;
            return text;
        }

        Button ButtonAt(Transform parent, string caption, float x, float y, float w, Action click)
        {
            var rect = Box(parent, caption, x, y, w, 31);
            var image = Paint(rect, action);
            var button = rect.gameObject.AddComponent<Button>();
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.targetGraphic = image;
            var colors = button.colors;
            colors.highlightedColor = colors.selectedColor = new Color(1, .85f, .87f);
            button.colors = colors;
            button.onClick.AddListener(() => click());
            Label(rect, caption, 0, 0, w - 8, 29, 20);
            return button;
        }

        void InstallButton()
        {
            var settings = (RectTransform)sign.Find("Setting");
            var rows = new[] { sign.Find("Load"), settings, null, sign.Find("Wishlist"), sign.Find("Bug"), sign.Find("Quit") };
            var rect = Box(sign, "Mods", 0, 0, settings.rect.width, settings.rect.height);
            rect.anchorMin = settings.anchorMin;
            rect.anchorMax = settings.anchorMax;
            rect.pivot = settings.pivot;
            rect.sizeDelta = settings.sizeDelta;
            rect.localScale = settings.localScale;
            var image = Paint(rect, settings.GetComponent<Image>());
            launcher = rect.gameObject.AddComponent<Button>();
            launcher.targetGraphic = image;
            launcher.colors = settings.GetComponent<Button>().colors;
            launcher.onClick.AddListener(() => Show(false, 0));
            var text = settings.GetComponentInChildren<TMP_Text>(true);
            var caption = Label(rect, "Mods", 0, 0, settings.rect.width, settings.rect.height, text.fontSize);
            caption.font = text.font;
            caption.fontSharedMaterial = text.fontSharedMaterial;
            caption.fontWeight = text.fontWeight;
            caption.fontStyle = text.fontStyle | FontStyles.Bold;
            caption.color = headingColor = text.color;
            rect.SetSiblingIndex(settings.GetSiblingIndex() + 1);
            rows[2] = rect;
            var origin = rows[0].localPosition;
            var step = (rows[5].localPosition - origin) / 5;
            for (int i = 0; i < rows.Length; i++) rows[i].localPosition = origin + i * step;
            var arrows = sign.GetComponent("ArrowButtonSet");
            if (!arrows) return;
            foreach (string field in new[] { "buttonList", "defaultButtonList" })
            {
                var info = arrows.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var list = info == null ? null : info.GetValue(arrows) as List<Button>;
                if (list == null || list.Contains(launcher)) continue;
                int index = list.IndexOf(settings.GetComponent<Button>());
                if (index >= 0) list.Insert(index + 1, launcher);
            }
        }

        sealed class FocusTarget
        {
            public Image Image;
            public Color Normal;
            public Action Press;
            public Action<int> Adjust;
        }

        readonly List<FocusTarget> targets = new List<FocusTarget>();
        int focus, openedFrame, firstFooter, pageCount, previousFocus;
        bool onWarnings;
        Gamepad currentPad;
        TMP_Text previousPage, nextPage;
        int heldDirection;
        float repeatAt;

        void Track(Image image, Action press, Action<int> adjust = null)
        {
            targets.Add(new FocusTarget { Image = image, Normal = image.color, Press = press, Adjust = adjust });
        }

        void Focus(int index)
        {
            if (targets.Count == 0) return;
            focus = (index + targets.Count) % targets.Count;
            for (int i = 0; i < targets.Count; i++)
            {
                var item = targets[i];
                item.Image.color = i == focus ? new Color(1f, .95f, .72f, 1f) : item.Normal;
            }
        }

        void SetPad(Gamepad pad)
        {
            currentPad = pad;
            heldDirection = 0;
            waitForNeutral = pad != null && (pad.dpad.ReadValue().sqrMagnitude > .25f || pad.leftStick.ReadValue().sqrMagnitude > .25f);
            if (previousPage && nextPage)
            {
                bool sony = pad != null && pad.layout.StartsWith("Dual", StringComparison.Ordinal);
                previousPage.text = pad == null ? "< PgUp" : sony ? "< L1" : "< LB";
                nextPage.text = pad == null ? "PgDn >" : sony ? "R1 >" : "RB >";
            }
            if (keys != null && keys.Direction() != Vector2.zero) waitForNeutral = true;
            Focus(focus);
        }

        sealed class MenuKeys
        {
            public KeyControl[] Up, Down, Left, Right, Accept, Cancel, Previous, Next;

            public MenuKeys(Keyboard keyboard)
            {
                var type = AccessTools.TypeByName("CustomMonoBehaviour");
                var field = type == null ? null : AccessTools.Field(type, "inputProvider");
                var provider = field == null ? null : field.GetValue(null);
                var lookup = provider == null ? null : AccessTools.Method(provider.GetType(), "GetInputAction", new[] { typeof(string) });
                Func<string, KeyControl[], KeyControl[]> resolve = (name, fallback) =>
                {
                    if (lookup == null) return fallback;
                    var action = lookup.Invoke(provider, new object[] { name }) as InputAction;
                    if (action == null) return fallback;
                    var keys = action.controls.OfType<KeyControl>().Where(k => k.device == keyboard).ToArray();
                    return keys.Length == 0 ? fallback : keys;
                };
                Up = resolve("Up", new[] { keyboard.upArrowKey, keyboard.wKey });
                Down = resolve("Down", new[] { keyboard.downArrowKey, keyboard.sKey });
                Left = resolve("Left", new[] { keyboard.leftArrowKey, keyboard.aKey });
                Right = resolve("Right", new[] { keyboard.rightArrowKey, keyboard.dKey });
                Accept = resolve("Interact", new[] { keyboard.spaceKey });
                Cancel = resolve("Escape", new[] { keyboard.escapeKey });
                Previous = resolve("TabPrev", new[] { keyboard.qKey });
                Next = resolve("TabNext", new[] { keyboard.eKey });
            }

            public static bool Pressed(KeyControl[] keys)
            {
                foreach (var key in keys) if (key.wasPressedThisFrame) return true;
                return false;
            }

            static int Held(KeyControl[] keys)
            {
                foreach (var key in keys) if (key.isPressed) return 1;
                return 0;
            }

            public Vector2 Direction()
            {
                return new Vector2(Held(Right) - Held(Left), Held(Up) - Held(Down));
            }
        }

        Keyboard keyboard;
        MenuKeys keys;

        void BindKeyboard()
        {
            keyboard = Keyboard.current;
            keys = keyboard == null ? null : new MenuKeys(keyboard);
        }

        void ReadNavigation()
        {
            if (Time.frameCount == openedFrame) return;
            if (keyboard != Keyboard.current) BindKeyboard();
            var pad = Gamepad.current;
            if (pad != currentPad) SetPad(pad);
            bool hasPad = pad != null && pad.enabled;
            bool hasKeys = keys != null && keyboard.enabled;
            if ((hasKeys && (MenuKeys.Pressed(keys.Cancel) || keyboard.escapeKey.wasPressedThisFrame)) ||
                (hasPad && pad.buttonEast.wasPressedThisFrame))
            {
                Back();
                return;
            }
            if (pageCount > 1)
            {
                bool next = (hasKeys && (MenuKeys.Pressed(keys.Next) || keyboard.pageDownKey.wasPressedThisFrame)) ||
                    (hasPad && pad.rightShoulder.wasPressedThisFrame);
                bool previous = (hasKeys && (MenuKeys.Pressed(keys.Previous) || keyboard.pageUpKey.wasPressedThisFrame)) ||
                    (hasPad && pad.leftShoulder.wasPressedThisFrame);
                if (next || previous)
                {
                    Show(onWarnings, (page + pageCount + (next ? 1 : -1)) % pageCount);
                    return;
                }
            }
            if (targets.Count == 0) return;
            var item = targets[focus];
            if ((hasKeys && (MenuKeys.Pressed(keys.Accept) || keyboard.enterKey.wasPressedThisFrame ||
                keyboard.numpadEnterKey.wasPressedThisFrame)) || (hasPad && pad.buttonSouth.wasPressedThisFrame))
            {
                if (item.Press != null) item.Press();
                return;
            }
            Vector2 stick = hasKeys ? keys.Direction() : Vector2.zero;
            if (hasPad && stick == Vector2.zero)
            {
                stick = pad.dpad.ReadValue();
                if (stick == Vector2.zero) stick = pad.leftStick.ReadValue();
            }
            if (waitForNeutral)
            {
                waitForNeutral = stick.sqrMagnitude > .16f;
                return;
            }
            int direction = 0;
            if (Mathf.Abs(stick.y) >= .55f && Mathf.Abs(stick.y) >= Mathf.Abs(stick.x))
                direction = stick.y > 0 ? -1 : 1;
            else if (Mathf.Abs(stick.x) >= .55f)
                direction = stick.x > 0 ? 2 : -2;
            if (direction == 0) { heldDirection = 0; return; }
            bool repeat = direction == heldDirection;
            if (repeat && Time.unscaledTime < repeatAt) return;
            heldDirection = direction;
            repeatAt = Time.unscaledTime + (repeat ? .12f : .4f);
            if (Math.Abs(direction) == 1) Focus(focus + direction);
            else if (item.Adjust != null) item.Adjust(direction / 2);
            else if (focus >= firstFooter)
            {
                int count = targets.Count - firstFooter;
                Focus(firstFooter + (focus - firstFooter + count + direction / 2) % count);
            }
        }


        void RestoreMenu()
        {
            var arrows = sign.GetComponent("ArrowButtonSet");
            if (!arrows) return;
            var type = arrows.GetType();
            var active = type.GetField("update");
            var list = type.GetField("buttonList");
            var buttons = list == null ? null : list.GetValue(arrows) as List<Button>;
            if (buttons == null || active == null || (bool)active.GetValue(arrows)) return;
            int index = buttons.IndexOf(launcher);
            var subscribe = type.GetMethod("Subscribe", new[] { typeof(Action), typeof(int) });
            if (index >= 0 && subscribe != null) subscribe.Invoke(arrows, new object[] { null, index });
        }

        void Update()
        {
            if (pendingPause && Time.unscaledTime >= retryAt) TrySetup(TryAttachPause);
            if (!launcher) return;
            if (pauseMenu && !overlay) return;
            if (pauseMenu && !pauseMenu.gameObject.activeInHierarchy)
            {
                if (overlay) Close();
                return;
            }
            if (overlay)
            {
                if (prompt) ReadInput();
                else ReadNavigation();
                return;
            }
            if (notified || Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + .25f;
            var logo = canvas.Find("Logo");
            var language = canvas.Find("LocaleBackground");
            if ((logo && logo.gameObject.activeInHierarchy) || (language && language.gameObject.activeInHierarchy)) return;
            notified = true;
            if (warnOnStartup.Value && issues.Count > 0) Show(true, 0);
        }

        void Close()
        {
            ReleaseInput();
            if (overlay) Destroy(overlay.gameObject);
            targets.Clear();
            overlay = null;
            if (hiddenMenu)
            {
                hiddenMenu.alpha = originalAlpha;
                hiddenMenu.blocksRaycasts = originalRaycasts;
                hiddenMenu = null;
            }
            if (pauseMenu)
            {
                if (!pauseMenu.gameObject.activeInHierarchy) return;
                modsSelected = true;
                sectionField.SetValue(pauseMenu, controlsSection);
            }
            else
            {
                sign.gameObject.SetActive(true);
                RestoreMenu();
            }
            if (EventSystem.current) EventSystem.current.SetSelectedGameObject(launcher.gameObject);
        }

        static ConfigEntryBase[] Settings(PluginInfo mod)
        {
            var config = mod.Instance.Config;
            return config.Keys.OrderBy(k => k.Section).ThenBy(k => k.Key).Select(k => config[k]).ToArray();
        }

        void Edit(PluginInfo mod)
        {
            returnPage = page;
            previousFocus = focus;
            repeatedKeys.Clear();
            foreach (var group in mod.Instance.Config.Keys.GroupBy(key => key.Key))
                if (group.Count() > 1) repeatedKeys.Add(group.Key);
            editing = mod;
            changes.Clear();
            Show(false, 0);
        }

        void Back()
        {
            if (editing == null)
            {
                if (onWarnings && issueReturnPage >= 0) Show(false, issueReturnPage);
                else Close();
                return;
            }
            editing = null;
            changes.Clear();
            Show(false, returnPage);
            Focus(Math.Min(previousFocus, targets.Count - 1));
        }

        void OpenConfig()
        {
            try
            {
                var path = Path.GetFullPath(editing.Instance.Config.ConfigFilePath);
                if (!File.Exists(path))
                {
                    status.text = "This mod hasn't created its config file yet.";
                    return;
                }

                // no default editor for .cfg on some installs
                var editor = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = editor,
                    Arguments = "\"" + path + "\"",
                    UseShellExecute = false
                }))
                {
                    status.text = "Restart after editing the file. Save can overwrite edits.";
                }
            }
            catch (Exception error)
            {
                Logger.LogWarning(error);
                status.text = "Couldn't open the config in Notepad.";
            }
        }

        void Save()
        {
            if (changes.Count == 0) { Back(); return; }
            var original = new List<KeyValuePair<ConfigEntryBase, object>>();
            var config = editing.Instance.Config;
            bool autoSave = config.SaveOnConfigSet;
            string path = config.ConfigFilePath;
            byte[] before = null;
            bool writing = false;
            try
            {
                if (File.Exists(path))
                {
                    using (var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                    using (var reader = new BinaryReader(file))
                        before = reader.ReadBytes(checked((int)file.Length));
                }
                config.SaveOnConfigSet = false;
                foreach (var change in changes)
                {
                    if (!ReferenceEquals(config[change.Key.Definition], change.Key))
                        throw new InvalidOperationException("Settings changed. Reopen the mod to refresh.");
                    original.Add(new KeyValuePair<ConfigEntryBase, object>(change.Key, change.Key.BoxedValue));
                    change.Key.BoxedValue = change.Value;
                }
                // file can get truncated before serialization
                writing = true;
                config.Save();
            }
            catch (Exception error)
            {
                Logger.LogError(error);
                status.text = "Couldn't save. Check the log and try again.";
                for (int i = original.Count - 1; i >= 0; i--)
                {
                    try { original[i].Key.BoxedValue = original[i].Value; }
                    catch (Exception rollback) { Logger.LogError(rollback); status.text = "Couldn't restore settings. Check the log."; }
                }
                if (writing && before != null)
                {
                    try { File.WriteAllBytes(path, before); }
                    catch (Exception restore) { Logger.LogError(restore); status.text = "Couldn't restore the file. Check the log."; }
                }
                return;
            }
            finally { config.SaveOnConfigSet = autoSave; }
            Back();
        }

        [StructLayout(LayoutKind.Explicit)]
        struct FloatBits
        {
            [FieldOffset(0)] public float Value;
            [FieldOffset(0)] public int Bits;
        }

        static float Advance(float value, float step, int direction)
        {
            float next = value + direction * step;
            if (next != value) return next;
            // 1% step can be under one float increment
            // step can round to zero for subnormal ranges
            if (value == 0) return direction * float.Epsilon;
            var bits = new FloatBits { Value = value };
            bits.Bits += value > 0 ? direction : -direction;
            return bits.Value;
        }

        static readonly string[] sliderFormats = {
            "0", "0.#", "0.##", "0.###", "0.####", "0.#####", "0.######", "0.#######", "0.########"
        };

        static string SliderText(float value, float min, float max, float step)
        {
            value = Mathf.Clamp(value, min, max);
            float magnitude = Mathf.Abs(value);
            if (magnitude == 0) return "0";
            if (magnitude < .000001f) return value.ToString("0.##e-0");
            if (magnitude < .0001f) return value.ToString("0.########");
            int digits = step > 0 ? Mathf.Clamp(Mathf.CeilToInt(-Mathf.Log10(step)) + 1, 0, 8) : 8;
            if (magnitude < 1) digits = Math.Max(digits, Mathf.CeilToInt(-Mathf.Log10(magnitude)) + 1);
            return ((double)value).ToString(sliderFormats[digits]);
        }

        readonly Dictionary<Type, PropertyInfo> listProperties = new Dictionary<Type, PropertyInfo>();

        Array Choices(ConfigEntryBase entry)
        {
            var limits = entry.Description.AcceptableValues;
            if (limits == null)
            {
                var type = entry.SettingType;
                return type.IsEnum && !type.IsDefined(typeof(FlagsAttribute), false) ? Enum.GetValues(type) : null;
            }

            var kind = limits.GetType();
            PropertyInfo list;
            if (!listProperties.TryGetValue(kind, out list))
            {
                list = kind.IsGenericType && kind.GetGenericTypeDefinition() == typeof(AcceptableValueList<>)
                    ? kind.GetProperty("AcceptableValues") : null;
                listProperties[kind] = list;
            }
            return list == null ? null : list.GetValue(limits, null) as Array;
        }

        void ChoiceArrows(RectTransform row, string key, Action<int> cycle)
        {
            ButtonAt(row, "<", 30, 0, 37, () => cycle(-1)).name = key + " previous";
            ButtonAt(row, ">", 207, 0, 37, () => cycle(1)).name = key + " next";
        }

        void DrawSetting(Image strip, ConfigEntryBase entry)
        {
            var row = strip.rectTransform;
            object value;
            if (!changes.TryGetValue(entry, out value)) value = entry.BoxedValue;
            var key = entry.Definition;
            string caption = repeatedKeys.Contains(key.Key) ? key.Section + " / " + key.Key : key.Key;
            var title = Label(row, caption, -110, 7, 225, 22, 20, TextAlignmentOptions.Left);
            title.color = headingColor;
            string detail = entry.Description.Description;
            Label(row, string.IsNullOrWhiteSpace(detail) ? key.Section : detail,
                -110, -10, 225, 17, 15, TextAlignmentOptions.Left);
            var limits = entry.Description.AcceptableValues;
            if (limits == null && (entry.SettingType == typeof(string) || entry.SettingType == typeof(KeyCode) ||
                entry.SettingType == typeof(KeyboardShortcut)))
            {
                InputButton(strip, entry, value);
                return;
            }
            if (value is bool && limits == null)
            {
                var box = Box(row, key.Key, 198, 0, 28, 28);
                var background = Paint(box, action);
                background.color = Color.white;
                var mark = Paint(Box(box, "Tick", 0, 0, 22, 22),
                    canvas.Find("SettingsMenu/SettingsPage/LocaleDropdown/Template/Viewport/Content/Item/Item Checkmark").GetComponent<Image>());
                var toggle = box.gameObject.AddComponent<Toggle>();
                toggle.navigation = new Navigation { mode = Navigation.Mode.None };
                toggle.targetGraphic = background;
                toggle.graphic = mark;
                toggle.isOn = (bool)value;
                Track(strip, () => toggle.isOn = !toggle.isOn,
                    direction => toggle.isOn = direction > 0);
                toggle.onValueChanged.AddListener(on => changes[entry] = on);
                return;
            }
            var ints = limits as AcceptableValueRange<int>;
            var floats = limits as AcceptableValueRange<float>;
            const int maxSliderInt = 1 << 24; // single precision has 24 significant bits, so consecutive integers stop at 2^24
            bool safeInt = ints != null && ints.MinValue >= -maxSliderInt && ints.MaxValue <= maxSliderInt;
            bool safeFloat = floats != null && !float.IsInfinity(floats.MaxValue - floats.MinValue)
                && floats.MaxValue > floats.MinValue;
            if (safeInt || safeFloat)
            {
                var original = canvas.Find("SettingsMenu/SettingsPage/MusicSlider").GetComponent<Slider>();
                var slider = Instantiate(original, row, false);
                slider.name = key.Key;
                slider.navigation = new Navigation { mode = Navigation.Mode.None };
                slider.onValueChanged = new Slider.SliderEvent();
                var trigger = slider.GetComponent<EventTrigger>();
                if (trigger) Destroy(trigger);
                var rect = (RectTransform)slider.transform;
                rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
                bool wideLabel = floats != null && floats.MaxValue - floats.MinValue < .0001f;
                rect.anchoredPosition = new Vector2(wideLabel ? 68 : 83, 0);
                rect.sizeDelta = new Vector2(wideLabel ? 107 : 137, 20);
                slider.wholeNumbers = ints != null;
                slider.minValue = ints != null ? ints.MinValue : floats.MinValue;
                slider.maxValue = ints != null ? ints.MaxValue : floats.MaxValue;
                slider.value = Convert.ToSingle(value);
                float step = ints != null ? 1f : (slider.maxValue - slider.minValue) / 100f;
                var number = Label(row, SliderText(slider.value, slider.minValue, slider.maxValue, step), wideLabel ? 175 : 190, 0, wideLabel ? 96 : 66, 26, 19);
                Track(strip, null, direction => slider.value = Advance(slider.value, step, direction));
                slider.onValueChanged.AddListener(v =>
                {
                    changes[entry] = ints != null ? (object)Mathf.RoundToInt(v) : v;
                    number.text = SliderText(v, slider.minValue, slider.maxValue, step);
                });
                return;
            }
            var options = Choices(entry);
            if (options == null || options.Length == 0)
            {

                if (limits == null && entry.SettingType.IsEnum && entry.SettingType.IsDefined(typeof(FlagsAttribute), false)
                    && FlagButtons(strip, entry, value)) return;
                if (TomlTypeConverter.CanConvert(entry.SettingType) && value != null)
                {
                    InputButton(strip, entry, value);
                    return;
                }
                Label(row, "Edit " + Path.GetFileName(editing.Instance.Config.ConfigFilePath), 121, 0, 196, 30, 18);
                return;
            }
            var choice = Label(row, Convert.ToString(value), 119, 0, 134, 28, 19);
            int selected = Array.IndexOf(options, value);
            Action<int> cycle = direction =>
            {
                selected = (selected + direction + options.Length) % options.Length;
                changes[entry] = options.GetValue(selected);
                choice.text = Convert.ToString(changes[entry]);
            };
            Track(strip, () => cycle(1), cycle);
            ChoiceArrows(row, entry.Definition.Key, cycle);
        }

        void Show(bool warnings, int index)
        {
            try { BuildPage(warnings, index); }
            catch (Exception error)
            {
                Logger.LogError(error);
                editing = null;
                changes.Clear();
                Close();
            }
        }

        void Warning(int index, float y)
        {
            var issue = issues[index];
            bool missing = issue.Value.StartsWith("Needs ", StringComparison.Ordinal);
            var colour = missing ? new Color(.79f, .43f, .08f) : new Color(.76f, .23f, .23f);
            var row = Box(card, "Row", 0, y, 470, 38);
            var bg = Paint(Box(row, "Background", 0, 0, 470, 38), action);
            var normal = new Color(1, .92f, .89f, .8f);
            bg.color = normal;
            var bar = Box(bg.transform, "Bar", -231, 0, 4, 32).gameObject.AddComponent<Image>();
            bar.color = colour;
            bar.raycastTarget = false;
            var icon = Paint(Box(bg.transform, "Icon", -209, 0, 24, 24), action);
            icon.color = colour;
            icon.raycastTarget = false;
            Label(icon.transform, missing ? "?" : "!", 0, 1, 22, 22, 21).color = Color.white;
            Label(row, issue.Key, 18, 8, 416, 20, 19, TextAlignmentOptions.Left).color = headingColor;
            Label(row, issue.Value, 18, -9, 416, 18, 17, TextAlignmentOptions.Left);

            var hover = bg.gameObject.AddComponent<EventTrigger>();
            var enter = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
            var exit = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
            enter.callback.AddListener(_ => bg.color = new Color(1f, .95f, .72f));
            exit.callback.AddListener(_ => bg.color = normal);
            hover.triggers.Add(enter);
            hover.triggers.Add(exit);
        }

        void BuildPage(bool warnings, int index)
        {
            if (!warnings) issueReturnPage = -1;
            if (!overlay) BindKeyboard();
            openedFrame = Time.frameCount;
            targets.Clear();
            onWarnings = warnings;
            if (EventSystem.current) EventSystem.current.SetSelectedGameObject(null);

            if (overlay) Destroy(overlay.gameObject);
            if (pauseMenu)
            {
                if (!hiddenMenu)
                {
                    hiddenMenu = pauseMenu.GetComponent<CanvasGroup>();
                    if (!hiddenMenu) hiddenMenu = pauseMenu.gameObject.AddComponent<CanvasGroup>();
                    originalAlpha = hiddenMenu.alpha;
                    originalRaycasts = hiddenMenu.blocksRaycasts;
                    hiddenMenu.alpha = 0;
                    hiddenMenu.blocksRaycasts = false;
                }
            }
            else sign.gameObject.SetActive(false);
            overlay = Box(canvas, "Mod browser", 0, 0, 0, 0);
            overlay.anchorMin = Vector2.zero;
            overlay.anchorMax = Vector2.one;
            var shade = Paint(overlay, board.transform.parent.GetComponent<Image>());
            // pause menu already dimmed
            if (pauseMenu) shade.color = Color.clear;
            var entries = editing == null ? new ConfigEntryBase[0] : Settings(editing);
            int count = editing != null ? entries.Length : warnings ? issues.Count : mods.Count;
            int pages = Mathf.Max(1, (count + pageSize - 1) / pageSize);
            pageCount = pages;
            page = Mathf.Clamp(index, 0, pages - 1);
            int visible = Math.Min(pageSize, count - page * pageSize);
            float height = 192 + 50 * visible;
            card = Box(overlay, "Panel", 0, 0, 530, height);
            Paint(card, board);
            float top = height / 2;
            float header = top - height * .13f - 14;
            float footer = -header + 3;
            float first = header - 63;
            foreach (var name in new[] { "GameObject", "GameObject (1)" })
            {
                var motif = board.transform.Find(name);
                if (motif) Paint(Box(card, name, name == "GameObject" ? -227 : 227, header + 4, 33, 32), motif.GetComponent<Image>());
            }
            Label(card, (editing != null ? editing.Metadata.Name : warnings ? "Mod startup issues" : "Mods") + (pages > 1 ? "  " + (page + 1) + "/" + pages : ""), 0, header, 260, 38, 30);
            status = Label(card, editing != null ? "Some changes may need a restart." : warnings ? "You can keep playing or fix these and restart." :
                count + (count == 1 ? " plugin" : " plugins") + "   /   BepInEx " + typeof(BaseUnityPlugin).Assembly.GetName().Version,
                0, header - 27, 475, 26, 18);
            for (int i = 0; i < pageSize && page * pageSize + i < count; i++)
            {
                int row = page * pageSize + i;
                float y = first - i * 42;
                if (warnings && editing == null)
                {
                    Warning(row, y);
                    continue;
                }
                var strip = Paint(Box(card, "Row", 0, y, 470, 38), action);
                strip.color = new Color(1, .9f, .9f, i % 2 == 0 ? .58f : .28f);
                if (editing != null)
                {
                    try { DrawSetting(strip, entries[row]); }
                    catch (Exception error)
                    {
                        Logger.LogWarning(error);
                        Label(strip.rectTransform, "Edit in .cfg file", 121, 0, 196, 30, 18);
                    }
                    continue;
                }
                var mod = mods[row];
                bool editable = mod.Instance && !failed.Contains(mod.Metadata.GUID) && mod.Instance.Config.Count > 0;
                if (editable)
                {
                    Track(strip, () => Edit(mod));
                    var edit = ButtonAt(card, "Edit", 185, y, 68, () => Edit(mod));
                    edit.name = "Edit " + mod.Metadata.Name;
                    var rowButton = strip.gameObject.AddComponent<Button>();
                    rowButton.navigation = new Navigation { mode = Navigation.Mode.None };
                    rowButton.targetGraphic = strip;
                    rowButton.onClick.AddListener(() => Edit(mod));
                }
                var title = Label(card, mod.Metadata.Name, -83, y + 7, 280, 22, 20, TextAlignmentOptions.Left);
                title.color = headingColor;
                var company = mod.Instance ? mod.Instance.GetType().Assembly.GetCustomAttributes(typeof(AssemblyCompanyAttribute), false)
                    .OfType<AssemblyCompanyAttribute>().FirstOrDefault() : null;
                string author = company == null ? "" : company.Company;
                if (author != null && author.StartsWith("http", StringComparison.OrdinalIgnoreCase)) author = "";
                Label(card, string.IsNullOrWhiteSpace(author) ? mod.Metadata.GUID : author, -83, y - 10, 280, 17, 15, TextAlignmentOptions.Left);
                Label(card, failed.Contains(mod.Metadata.GUID) ? "Error" : "v" + mod.Metadata.Version, editable ? 98 : 170, y, 87, 32, 19, TextAlignmentOptions.Right);
            }
            previousPage = nextPage = null;
            if (pages > 1)
            {
                previousPage = ButtonAt(card, "<", -166, header, 62, () => Show(warnings, (page + pages - 1) % pages))
                    .GetComponentInChildren<TMP_Text>();

                nextPage = ButtonAt(card, ">", 166, header, 62, () => Show(warnings, (page + 1) % pages))
                    .GetComponentInChildren<TMP_Text>();
            }
            var buttons = new List<KeyValuePair<string, Action>>();
            if (editing != null)
            {
                buttons.Add(new KeyValuePair<string, Action>("Save", Save));
                buttons.Add(new KeyValuePair<string, Action>("Open Config", OpenConfig));
            }
            else if (warnings && issueReturnPage < 0) buttons.Add(new KeyValuePair<string, Action>("View mods", () => Show(false, 0)));
            else
            {
                if (!warnings && issues.Count > 0) buttons.Add(new KeyValuePair<string, Action>("Issues (" + issues.Count + ")", () => { issueReturnPage = page; Show(true, 0); }));

            }
            buttons.Add(new KeyValuePair<string, Action>(editing != null ? "Cancel" : warnings && issueReturnPage < 0 ? "Got it" : "Back", Back));
            firstFooter = targets.Count;
            float width = 470f / buttons.Count;
            for (int i = 0; i < buttons.Count; i++)
            {
                var button = ButtonAt(card, buttons[i].Key, -235 + width * (i + .5f), footer, width - 8, buttons[i].Value);
                Track(button.image, buttons[i].Value);
            }
            focus = warnings ? targets.Count - 1 : 0;
            SetPad(Gamepad.current);
        }
    }
}
