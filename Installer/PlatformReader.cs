// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using CrestronHomeDevTools;

namespace TouchpanelDirect.Setup;

// Read the same map as the platform. Never serialise the connection and weather settings.
internal static class PlatformReader
{
    private sealed record Plan(Room[] Rooms);
    private sealed record Room(int Location, string Label, string Source, string Panels);
    private sealed record Panel(string Kind, string Address, string IpId, int Room, string? ProfileJson, string? RfId = null, string? Project = null);

    internal static object Snapshot(string map, string setup, string status, IEnumerable<DeviceInfo> children,
        IReadOnlyDictionary<int,string?> names, bool diagnostics = false)
    {
        var targets = string.IsNullOrWhiteSpace(map) ? [] : RoomMap.Parse(map);
        var rooms = string.IsNullOrWhiteSpace(setup) || setup=="[]" ? [] :
            JsonSerializer.Deserialize<Plan>(setup)?.Rooms ?? throw new InvalidDataException();
        var byRoom = rooms.ToDictionary(r => r.Location);
        var siblings = children.OrderBy(d => d.Id).ToArray();
        var peers = new Dictionary<string, (string Address, bool Gateway)>();
        var remotes = new HashSet<(string, string)>();
        static bool Valid(string id) => Regex.IsMatch(id, @"\A[0-9A-F]{2}\z") &&
            Convert.ToInt32(id, 16) is >= 3 and <= 254;
        var addresses = new HashSet<string>();
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            map, setup, children = siblings.Select(d => new { d.Id, d.Model, d.LocationId, d.ManagedDeviceId })
        })));
        var states = status.Split('|',2)[0].Split(", ");
        var rows = targets.Select(target => {
            int location = target.Location;
            var matches = siblings.Where(d => d.LocationId == location || d.ManagedDeviceId == target.Key).ToArray();
            var child = matches.Length == 1 && matches[0].Model == RoomCommissioning.ChildModel &&
                matches[0].LocationId == location && matches[0].ManagedDeviceId == target.Key ? matches[0] : null;
            byRoom.Remove(location, out var room);
            var panels = room == null ? [] :
                JsonSerializer.Deserialize<Panel[]>(room.Panels) ?? throw new InvalidDataException();
            string[] history = diagnostics && child != null &&
                child.PropertyValues.TryGetValue("inputHistory", out var log) && log.ValueKind == JsonValueKind.String
                ? (log.GetString() ?? "").Split('\n') : [];
            var endpoints = panels.Select(p => {
                var id = p.IpId.ToUpperInvariant();
                bool gateway = p.Kind == "TSR-302";
                string? rf = p.RfId?.ToUpperInvariant();
                if (p.Room != location || !Valid(id) || p.Kind is not ("TSR-310" or "Touchpanel" or "TSR-302" or "Go") ||
                    (p.Kind == "Go" && !System.Text.RegularExpressions.Regex.IsMatch(p.Project ?? "", @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,62}\z")) ||
                    (gateway ? rf == null || !Valid(rf) || !remotes.Add((id, rf)) ||
                        string.IsNullOrWhiteSpace(p.ProfileJson) : rf != null))
                    throw new InvalidDataException("Invalid panel or duplicate RF ID on a gateway.");

                if (peers.TryGetValue(id, out var peer))
                {
                    if (!gateway || !peer.Gateway || peer.Address != p.Address)
                        throw new InvalidDataException("IP ID is already assigned.");
                }
                else
                {
                    if (!addresses.Add(p.Address))
                        throw new InvalidDataException("Address is already assigned.");
                    peers.Add(id, (p.Address, gateway));
                }
                string prefix = "IP" + id + (gateway ? "/RF" + rf : "");
                var state = new[]{"Ready","Waiting","Signing on","Starting","GatewayOnline"}.FirstOrDefault(s =>
                    states.Any(x => x.StartsWith($"{prefix} {s} R{location} ", StringComparison.Ordinal)));
                var recent = diagnostics ? history.Where(line => line.StartsWith(prefix + " ", StringComparison.Ordinal))
                    .TakeLast(24).ToArray() : null;
                return new { p.Kind, p.Address, ipId=id, rfId=rf, p.ProfileJson, p.Project, state, recent };
            }).ToArray();
            bool known = names.TryGetValue(location, out var name);
            return new { location, label=room?.Label ?? name ?? $"Room {location}", source=room?.Source,
                childId=child?.Id, eventMode=target.Mode, target.Devices, panels=endpoints,
                issue= !known ? "Room missing in Home" : matches.Length == 0 ? "Awaiting placement" :
                    child == null ? "Check child identity" : null };
        }).ToArray();
        if (byRoom.Count != 0) throw new InvalidDataException();
        var unmatched = siblings.Where(d => !rows.Any(r => r.childId == d.Id)).Select(d => d.Id).ToArray();
        return new { revision, rooms=rows, unmatched };
    }
}