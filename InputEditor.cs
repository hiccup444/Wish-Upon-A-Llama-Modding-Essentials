using System;
using System.Linq;
using System.Globalization;
using UnityInput = BepInEx.UnityInput;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Sniccup
{
    public sealed partial class Essentials
    {
        ConfigEntryBase inputEntry;
        RectTransform prompt;
        TMP_Text preview;
        Keyboard typingDevice;
        string buffer;
        bool replaceText;
        int promptFrame;

        static bool Binding(Type type)
        {
            return type == typeof(KeyCode) || type == typeof(KeyboardShortcut);
        }

        static bool Numeric(Type type)
        {
            var code = Type.GetTypeCode(type);
            return !type.IsEnum && code >= TypeCode.SByte && code <= TypeCode.Decimal;
        }

        static string Display(ConfigEntryBase entry, object value, CultureInfo culture = null)
        {
            if (value is string || Binding(entry.SettingType)) return Convert.ToString(value) ?? "";
            if (culture == null) culture = CultureInfo.CurrentCulture;
            if (value is float) return ((float)value).ToString("R", culture);
            if (value is double) return ((double)value).ToString("R", culture);
            if (Numeric(entry.SettingType)) return Convert.ToString(value, culture);
            return TomlTypeConverter.ConvertToString(value, entry.SettingType);
        }

        static ulong Bits(object flag)
        {
            return Enum.GetUnderlyingType(flag.GetType()) == typeof(ulong)
                ? Convert.ToUInt64(flag) : unchecked((ulong)Convert.ToInt64(flag));
        }

        bool FlagButtons(Image strip, ConfigEntryBase entry, object value)
        {
            var row = strip.rectTransform;
            var type = entry.SettingType;
            var flags = Enum.GetValues(type).Cast<object>().Distinct().ToArray();
            if (flags.Length == 0) return false;
            ulong bits = Bits(value);
            int index = Array.FindIndex(flags, f => Bits(f) != 0 && (bits & Bits(f)) == Bits(f));
            if (index < 0) index = Math.Max(0, Array.FindIndex(flags, f => Bits(f) != 0));
            TMP_Text caption = null;
            Action refresh = () =>
            {
                ulong mask = Bits(flags[index]);
                bool on = mask == 0 ? bits == 0 : (bits & mask) == mask;
                caption.text = flags[index] + (on ? " (On)" : " (Off)");
            };
            Action toggle = () =>
            {
                ulong mask = Bits(flags[index]);
                bits = mask == 0 ? 0 : (bits & mask) == mask ? bits & ~mask : bits | mask;
                changes[entry] = Enum.ToObject(type, bits);
                refresh();
            };
            Action<int> cycle = d => { index = (index + d + flags.Length) % flags.Length; refresh(); };
            var button = ButtonAt(row, "Flag", 119, 0, 134, toggle);
            caption = button.GetComponentInChildren<TMP_Text>();
            refresh();
            ChoiceArrows(row, entry.Definition.Key, cycle);
            Track(strip, toggle, cycle);
            return true;
        }

        TMP_Text inputHint;

        void AcceptText()
        {
            var type = inputEntry.SettingType;
            object result;
            try
            {
                if (type == typeof(string)) result = buffer;
                else if (Numeric(type))
                {
                    // treat 1,5 as 1.5
                    var format = CultureInfo.CurrentCulture.NumberFormat;
                    string numberText = buffer.Replace(format.NumberDecimalSeparator, ".").Replace(',', '.');
                    result = Convert.ChangeType(numberText, type, CultureInfo.InvariantCulture);
                    if (result is float || result is double)
                    {
                        double number = Convert.ToDouble(result);
                        if (double.IsNaN(number) || double.IsInfinity(number)) throw new FormatException();
                    }
                }
                else
                {
                    result = TomlTypeConverter.ConvertToValue(buffer, type);
                    if (!type.IsInstanceOfType(result) || !string.Equals(Display(inputEntry, result), buffer, StringComparison.OrdinalIgnoreCase))
                    {
                        inputHint.text = "Use the same format as the original value.";
                        return;
                    }
                }
                if (Numeric(type) && !Equals(result, TomlTypeConverter.ConvertToValue(Display(inputEntry, result, CultureInfo.InvariantCulture), type)))
                    throw new FormatException();
            }
            catch (Exception)
            {
                inputHint.text = "Invalid value. Check the format and try again.";
                return;
            }
            EndInput(result);
        }

        void InputButton(Image strip, ConfigEntryBase entry, object value)
        {
            var row = strip.rectTransform;
            string caption = Display(entry, value);
            if (string.IsNullOrEmpty(caption)) caption = "Edit text";
            var button = ButtonAt(row, caption, 117, 0, 205, () => BeginInput(entry, value));
            button.name = "Edit " + entry.Definition.Key;
            var label = button.GetComponentInChildren<TMP_Text>();
            Action<int> adjust = null;
            if (Numeric(entry.SettingType)) adjust = direction =>
            {
                try
                {
                    var type = entry.SettingType;
                    object next;
                    if (value is double) next = (double)value + direction;
                    else if (value is float) next = (float)value + direction;
                    else next = Convert.ChangeType(Convert.ToDecimal(value) + direction, type, CultureInfo.InvariantCulture);
                    var limits = entry.Description.AcceptableValues;
                    if (limits != null && !limits.IsValid(next)) return;
                    label.text = Display(entry, next);
                    changes[entry] = value = next;
                }
                catch (OverflowException) { } // at the type limit
            };
            Track(strip, () => BeginInput(entry, value), adjust);
        }

        void BeginInput(ConfigEntryBase entry, object value)
        {
            if (prompt) return;
            inputEntry = entry;
            promptFrame = Time.frameCount;
            pendingModifier = KeyCode.None;
            leftPending = false;
            deleteSince = -1;
            bool text = !Binding(entry.SettingType);
            prompt = Box(overlay, "Input", 0, 0, 0, 0);
            prompt.anchorMin = Vector2.zero;
            prompt.anchorMax = Vector2.one;
            Paint(prompt, board.transform.parent.GetComponent<Image>());
            var panel = Box(prompt, "Edit setting", 0, 0, 492, 228);
            Paint(panel, board);
            Label(panel, entry.Definition.Key, 0, 67, 430, 30, 24);
            string hint = text ? "Type to replace the text. Enter to accept." :
                entry.SettingType == typeof(KeyboardShortcut) ? "Press a shortcut or tap a modifier." : "Press a key or mouse button.";
            var range = entry.Description.AcceptableValues;
            if (text && Numeric(entry.SettingType))
            {
                hint = "Type a number. Enter to accept.";
                if (range != null)
                {
                    var min = range.GetType().GetProperty("MinValue");
                    var max = range.GetType().GetProperty("MaxValue");
                    if (min != null && max != null)
                        hint = "Range: " + min.GetValue(range, null) + " to " + max.GetValue(range, null);
                }
            }
            inputHint = Label(panel, hint, 0, 36, 445, 25, 18);
            var field = Box(panel, "Value", 0, 0, 410, 33);
            Paint(field, action).color = Color.white;
            buffer = Display(entry, value) ?? "";
            preview = Label(field, buffer, 0, 0, 398, 30, 20);
            preview.color = headingColor;
            if (text)
            {
                replaceText = true;
                typingDevice = Keyboard.current;
                if (typingDevice != null) typingDevice.onTextInput += TypeCharacter;
                ButtonAt(panel, "Done", -105, -53, 197, AcceptText);
            }
            else if (entry.Description.AcceptableValues == null)
            {
                clearButton = ButtonAt(panel, "Clear", -105, -53, 197, ClearBinding);
                Label(panel, "Hold Delete or press X / Square to clear.", 0, -26, 430, 19, 16);
            }
            cancelButton = ButtonAt(panel, "Cancel", 105, -53, 197, () => EndInput(null));
        }

        void TypeCharacter(char ch)
        {
            if (Time.frameCount == promptFrame || char.IsControl(ch)) return;
            if (typingDevice != null && typingDevice.ctrlKey.isPressed) return;
            if (replaceText) buffer = "";
            replaceText = false;
            buffer += ch;
            preview.text = buffer;
        }

        void ReleaseInput()
        {
            if (typingDevice != null) typingDevice.onTextInput -= TypeCharacter;
            typingDevice = null;
            inputEntry = null;
            clearButton = cancelButton = null;
            leftModifiers = null;
            if (prompt) Destroy(prompt.gameObject);
            prompt = null;
        }

        void EndInput(object result)
        {
            int selected = focus;
            if (result != null)
            {
                var limits = inputEntry.Description.AcceptableValues;
                if (limits != null && !limits.IsValid(result))
                {
                    inputHint.text = "That value isn't allowed for this setting.";
                    return;
                }
                changes[inputEntry] = result;
            }
            ReleaseInput();
            Show(false, page);
            Focus(Math.Min(selected, targets.Count - 1));
        }

        static readonly KeyCode[] modifiers = {
            KeyCode.LeftControl, KeyCode.RightControl, KeyCode.LeftShift,
            KeyCode.RightShift, KeyCode.LeftAlt, KeyCode.RightAlt
        };

        Button clearButton, cancelButton;
        KeyCode pendingModifier;
        float deleteSince;
        bool leftPending;
        KeyCode[] leftModifiers;

        void ClearBinding()
        {
            EndInput(inputEntry.SettingType == typeof(KeyCode) ? (object)KeyCode.None : new KeyboardShortcut(KeyCode.None));
        }

        // BepInEx 5 GetKey misses mouse buttons and throws on None
        void HookMouseKeys()
        {
            var type = typeof(UnityInput).Assembly.GetType("BepInEx.NewInputSystem");
            if (type == null)
            {
                Logger.LogWarning("BepInEx.NewInputSystem missing. Mouse bindings may not work.");
                return;
            }
            foreach (var suffix in new[] { "", "Down", "Up" })
            {
                var name = "GetKey" + suffix;
                var method = HarmonyLib.AccessTools.DeclaredMethod(type, name, new[] { typeof(KeyCode) });
                if (method == null || method.ReturnType != typeof(bool))
                {
                    Logger.LogWarning("Skipping mouse support for " + name + "(KeyCode). Signature changed.");
                    continue;
                }
                TrySetup(() => hooks.Patch(method, new HarmonyLib.HarmonyMethod(typeof(Essentials), "MouseKey" + suffix)));
            }
        }

        static UnityEngine.InputSystem.Controls.ButtonControl MouseControl(KeyCode code)
        {
            var mouse = Mouse.current;
            if (mouse == null || !mouse.enabled) return null;
            switch (code)
            {
                case KeyCode.Mouse0: return mouse.leftButton;
                case KeyCode.Mouse1: return mouse.rightButton;
                case KeyCode.Mouse2: return mouse.middleButton;
                case KeyCode.Mouse3: return mouse.backButton;
                case KeyCode.Mouse4: return mouse.forwardButton;
                default: return null;
            }
        }

        static bool MouseKey(KeyCode __0, ref bool __result)
        {
            if (__0 == KeyCode.None) { __result = false; return false; }
            if (__0 < KeyCode.Mouse0 || __0 > KeyCode.Mouse4) return true;
            var control = MouseControl(__0);
            __result = control != null && control.isPressed;
            return false;
        }

        static bool MouseKeyDown(KeyCode __0, ref bool __result)
        {
            if (__0 == KeyCode.None) { __result = false; return false; }
            if (__0 < KeyCode.Mouse0 || __0 > KeyCode.Mouse4) return true;
            var control = MouseControl(__0);
            __result = control != null && control.wasPressedThisFrame;
            return false;
        }

        static bool MouseKeyUp(KeyCode __0, ref bool __result)
        {
            if (__0 == KeyCode.None) { __result = false; return false; }
            if (__0 < KeyCode.Mouse0 || __0 > KeyCode.Mouse4) return true;
            var control = MouseControl(__0);
            __result = control != null && control.wasReleasedThisFrame;
            return false;
        }

        bool OverBindingButtons(Vector2 position)
        {
            var root = prompt.GetComponentInParent<Canvas>().rootCanvas;
            var camera = root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
            return (clearButton && RectTransformUtility.RectangleContainsScreenPoint((RectTransform)clearButton.transform, position, camera))
                || (cancelButton && RectTransformUtility.RectangleContainsScreenPoint((RectTransform)cancelButton.transform, position, camera));
        }

        static readonly KeyCode[] noModifiers = new KeyCode[0];

        static bool AnyModifierHeld()
        {
            foreach (var key in modifiers)
                if (UnityInput.Current.GetKey(key)) return true;
            return false;
        }

        readonly KeyCode[] modifierBuffer = new KeyCode[modifiers.Length];

        KeyCode[] HeldModifiers(KeyCode main)
        {
            var kb = Keyboard.current;
            if (kb == null || !kb.enabled) return noModifiers;
            int count = 0;
            foreach (var key in modifiers)
                if (key != main && UnityInput.Current.GetKey(key)) modifierBuffer[count++] = key;
            if (count == 0) return noModifiers;
            var held = new KeyCode[count];
            Array.Copy(modifierBuffer, held, count);
            return held;
        }

        void Capture(KeyCode code, KeyCode[] held = null)
        {
            pendingModifier = KeyCode.None;
            deleteSince = -1;
            leftPending = false;
            if (inputEntry.SettingType == typeof(KeyboardShortcut))
                EndInput(new KeyboardShortcut(code, held ?? HeldModifiers(code)));
            else EndInput(code);
        }

        void ReadBinding(Keyboard kb, Gamepad pad)
        {
            if (clearButton && pad != null && pad.enabled && pad.buttonWest.wasPressedThisFrame)
            {
                ClearBinding();
                return;
            }

            var mouse = Mouse.current;
            if (mouse != null && mouse.enabled)
            {
                for (var code = KeyCode.Mouse0; code <= KeyCode.Mouse4; code++)
                {
                    if (!MouseControl(code).wasPressedThisFrame) continue;
                    if (code != KeyCode.Mouse0) { Capture(code); return; }
                    var pos = mouse.position.ReadValue();
                    if (OverBindingButtons(pos)) return;
                    // avoid click-through on release
                    leftPending = true;
                    if (inputEntry.SettingType == typeof(KeyboardShortcut)) leftModifiers = HeldModifiers(code);
                }
                if (leftPending)
                {
                    if (mouse.leftButton.wasReleasedThisFrame) Capture(KeyCode.Mouse0, leftModifiers);
                    return;
                }
            }
            else leftPending = false;

            if (kb == null || !kb.enabled)
            {
                pendingModifier = KeyCode.None;
                deleteSince = -1;
                return;
            }
            if (deleteSince >= 0)
            {
                if (Time.unscaledTime - deleteSince >= .6f) ClearBinding();
                else if (kb.deleteKey.wasReleasedThisFrame) Capture(KeyCode.Delete);
                return;
            }
            if (clearButton && kb.deleteKey.wasPressedThisFrame && !AnyModifierHeld())
            {
                deleteSince = Time.unscaledTime;
                if (kb.deleteKey.wasReleasedThisFrame) Capture(KeyCode.Delete);
                return;
            }

            bool pressed = false;
            var keys = kb.allKeys;
            for (int i = 0; i < keys.Count; i++)
                if (keys[i].wasPressedThisFrame) { pressed = true; break; }
            if (pressed)
            {
                var input = UnityInput.Current;
                bool shortcut = inputEntry.SettingType == typeof(KeyboardShortcut);
                foreach (var code in input.SupportedKeyCodes)
                {
                    if (code == KeyCode.None || code >= KeyCode.Mouse0 || !input.GetKeyDown(code)) continue;
                    if (shortcut && modifiers.Contains(code)) pendingModifier = code;
                    else { Capture(code); return; }
                }
            }
            // modifier tapped on its own
            if (pendingModifier != KeyCode.None && UnityInput.Current.GetKeyUp(pendingModifier))
                Capture(pendingModifier);
        }

        void ReadInput()
        {
            if (Time.frameCount == promptFrame) return;
            var kb = Keyboard.current;
            var pad = Gamepad.current;
            if ((kb != null && kb.escapeKey.wasPressedThisFrame) || (pad != null && pad.buttonEast.wasPressedThisFrame))
            {
                EndInput(null);
                return;
            }
            if (Binding(inputEntry.SettingType))
            {
                ReadBinding(kb, pad);
                return;
            }
            if (kb == null || !kb.enabled) return;
            if (typingDevice != kb)
            {
                if (typingDevice != null) typingDevice.onTextInput -= TypeCharacter;
                typingDevice = kb;
                kb.onTextInput += TypeCharacter;
            }
            if (kb.ctrlKey.isPressed && kb.vKey.wasPressedThisFrame)
            {
                string pasted = GUIUtility.systemCopyBuffer ?? "";
                buffer = (replaceText ? "" : buffer) + new string(pasted.Where(c => !char.IsControl(c)).ToArray());
                replaceText = false;
                preview.text = buffer;
                return;
            }
            if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)
            {
                AcceptText();
                return;
            }
            if (kb.backspaceKey.wasPressedThisFrame || kb.deleteKey.wasPressedThisFrame)
            {
                if (replaceText) buffer = "";
                else if (buffer.Length > 0)
                {
                    int last = buffer.Length - 1;
                    if (last > 0 && char.IsSurrogatePair(buffer, last - 1)) last--;
                    buffer = buffer.Substring(0, last);
                }
                replaceText = false;
                preview.text = buffer;
            }
        }
    }
}
