// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TouchpanelDirect
{
    public sealed class RoomMap
    {
        public int Location { get; }
        // Entries written before build 11 have no mode. Keep their event IDs until reviewed.
        public string Mode { get; }
        public string Retained { get; }
        public IEnumerable<string> RetainedNames => Retained.Length == 0 ? Array.Empty<string>() : Retained.Split(',');
        public const string BASIC = "basic";
        public const string ADVANCED = "advanced";
        public const string LEGACY = "legacy";
        public IReadOnlyList<int> Devices { get; }
        public string Key => "room" + Location.ToString(CultureInfo.InvariantCulture);
        public static string EventId(int id) => "selectDevice" + id.ToString(CultureInfo.InvariantCulture);

        // Both the installer and the child resolve the effective action after source aliases.
        // The original primary navigation names are part of the programming contract.
        public static string ControlName(string mode, int bank, string action)
        {
            switch (action)
            {
                case "VolumeUpPressed":
                case "VolumeUpReleased":
                case "VolumeDownPressed":
                case "VolumeDownReleased":
                case "Mute":
                    return action;
                case "Up":
                case "Down":
                case "Left":
                case "Right":
                case "Select":
                case "Menu":
                case "Guide":
                case "Back":
                case "Exit":
                case "Play":
                case "Pause":
                    if (bank == 1)
                        return action == "Exit" ? "Back" : action;
                    break;
                case "Main":
                case "Ignore":
                case "Inactive":
                case "Last":
                case "SelectSource":
                case "PowerOff":
                case "TogglePower":
                    return "";
                default:
                    if (mode == BASIC || action.Contains("."))
                        return "";
                    if (action.StartsWith("Custom", StringComparison.Ordinal))
                        return action;
                    break;
            }

            return bank == 0 ? "" : "Source" + bank.ToString(CultureInfo.InvariantCulture) + action;
        }

        public static string AppEvent(int number)
        {
            if (number < 1 || number > 72) throw new FormatException("Invalid application event.");
            return "App" + number.ToString(CultureInfo.InvariantCulture);
        }

        private static int Id(string s)
        {
            if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id <= 0)
                throw new FormatException("Expected positive Home IDs.");
            return id;
        }

        private RoomMap(string item)
        {
            var parts = item.Split(':');
            if (parts.Length != 2 && parts.Length != 3)
                throw new FormatException("Use location:device,device with an optional event mode.");
            var visibility = parts.Length == 2 ? new[] { LEGACY } : parts[2].Split('+');
            Mode = visibility[0];
            Retained = visibility.Length == 2 ? visibility[1] : "";
            if (visibility.Length > 2 || visibility.Length == 2 && Retained.Length == 0 ||
                RetainedNames.Any(n => n.Length == 0 || n.Length > 32 ||
                    n.Any(c => !(c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || c >= '0' && c <= '9'))) ||
                RetainedNames.Distinct(StringComparer.Ordinal).Count() != RetainedNames.Count())
                throw new FormatException("Invalid retained events.");
            if (parts.Length == 3 && Mode != BASIC && Mode != ADVANCED)
                throw new FormatException("Choose Basic or Advanced room events.");
            Location = Id(parts[0]);
            var ids = parts[1].Length == 0 ? new int[0] : parts[1].Split(',').Select(Id).OrderBy(x => x).ToArray();
            if (ids.Distinct().Count() != ids.Length) throw new FormatException("Duplicate device in a room.");
            Devices = Array.AsReadOnly(ids);
        }

        public static RoomMap[] Parse(string text)
        {
            var rooms = (text ?? "").Split(';').Select(s => new RoomMap(s)).ToArray();
            if (rooms.Select(r => r.Location).Distinct().Count() != rooms.Length)
                throw new FormatException("Duplicate Home location.");
            return rooms;
        }
    }
}
