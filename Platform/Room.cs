// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TouchpanelDirect.Runtime;
using Crestron.DeviceDrivers.EntityModel.Data;
using Crestron.DeviceDrivers.SDK.EntityModel;
using Crestron.DeviceDrivers.SDK.EntityModel.Attributes;

namespace TouchpanelDirect
{
    public sealed class Room : ReflectedAttributeDriverEntity, IDisposable
    {
        // The event is owned by this controller. No static message bus or per-room thread.
        private sealed class Selection : EventInstance
        {
            private event Action<DriverEntityEvent> handlers;
            public Selection(string label, bool programmable = true) : base(new DriverEntityEventDefinition(
                new Dictionary<string,DriverEntityPropertyDefinition>(),
                new DriverEntityLocalizedString(label, null)),
                new DriverEntityEventMetadata(programmable, new string[0])) {}
            public override Action Subscribe(object owner, Action<DriverEntityEvent> send, EntityTypeLookup lookup)
            {
                handlers += send;
                return () => handlers -= send;
            }
            public void Emit(string id) => handlers?.Invoke(new DriverEntityEvent(id, null));
        }

        public RoomMap Map { get; private set; }
        private readonly Dictionary<int,Selection> events = new Dictionary<int,Selection>();
        private volatile bool stopped;
        [EntityProperty(Id="onlineIndicator:isOnline", Type=DriverEntityValueType.Boolean)]
        public bool Online => !stopped;
        [EntityProperty(Id="readyIndicator:isReady", Type=DriverEntityValueType.Boolean)]
        public bool Ready => !stopped;
        [EntityProperty(Id="homeLocationId")]
        public string Location => Map.Location.ToString(System.Globalization.CultureInfo.InvariantCulture);

        private volatile InputHistory capture;
        private int publishing;
        private int changed;

        [EntityProperty(Id="inputHistory")]
        public string RecentInputs => capture?.Latest ?? "";

        internal InputHistory Capture => capture;

        internal void SetDiagnostics(bool enabled)
        {
            if (stopped || enabled == (capture != null))
                return;

            var previous = capture;
            capture = enabled ? new InputHistory((origin, _) => PublishHistory(origin)) : null;
            previous?.Dispose();
            PublishHistory(capture);
        }

        private void PublishHistory(InputHistory origin)
        {
            if (stopped || origin != capture)
                return;

            // Serialize notifications when configuration changes during a pending flush.
            Interlocked.Exchange(ref changed, 1);
            do
            {
                if (Interlocked.CompareExchange(ref publishing, 1, 0) != 0)
                    return;
                try
                {
                    Interlocked.Exchange(ref changed, 0);
                    if (!stopped)
                        NotifyPropertyChanged("inputHistory", new DriverEntityValue(RecentInputs));
                }
                finally
                {
                    Interlocked.Exchange(ref publishing, 0);
                }
            }
            while (Volatile.Read(ref changed) != 0);
        }

        public Room(RoomMap map) : this(map, null) { }

        internal Room(RoomMap map, PanelBridge panels) : base(map.Key)
        {
            Map = map;
            foreach (var device in map.Devices)
            {
                var selection = new Selection("Select device " + device);
                events.Add(device, selection);
                AddEvent(this, RoomMap.EventId(device), selection);
            }
            ApplyControls(map, panels, false);
        }

        // The event ID and the dispatch path are independent of programming visibility.
        // SDK 30 event metadata is immutable. Batch the replacement definitions so Home
        // observes a single complete definition, never an intermediate list.
        private volatile Dictionary<string, bool> controls = new Dictionary<string, bool>();
        internal void ApplyControls(RoomMap map, PanelBridge panels, bool notify = true)
        {
            Map = map;
            var previous = controls;
            var names = map.Mode == RoomMap.LEGACY ? TouchpanelDirect.Runtime.Mapping.ControlEvents().Concat(
                    (panels?.Controls(map, RoomMap.ADVANCED) ?? Array.Empty<string>()).Where(n => n.StartsWith("App", StringComparison.Ordinal)))
                : panels?.Controls(map, RoomMap.ADVANCED) ?? Array.Empty<string>();
            var visible = map.Mode == RoomMap.BASIC
                ? new HashSet<string>(panels?.Controls(map, RoomMap.BASIC) ?? Array.Empty<string>(), StringComparer.Ordinal)
                : null;
            // A Home assignment needs a programmable event even after installation.
            visible?.UnionWith(map.RetainedNames);
            var next = names.Concat(map.RetainedNames).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal)
                .ToDictionary(n => n, n => visible == null || visible.Contains(n), StringComparer.Ordinal);
            if (previous.Count == next.Count && next.All(p => previous.TryGetValue(p.Key, out var v) && p.Value == v))
                return;

            using (DefinitionLock.Enter())
            {
                foreach (var prior in previous)
                    if (!next.TryGetValue(prior.Key, out var value) || prior.Value != value)
                        RemoveEvent("control" + prior.Key);

                foreach (var item in next)
                    if (!previous.TryGetValue(item.Key, out var value) || item.Value != value)
                        AddEvent(this, "control" + item.Key, new Selection(item.Key, item.Value));

                controls = next;
            }

            if (notify)
                RaiseDefinitionChangedEvent();
        }
        private long dispatchCount;

        // Record the event actually emitted by this child in the existing panel status.
        internal string Control(string command)
        {
            if (stopped || !controls.ContainsKey(command))
                return "unmapped";

            string eventId = "control" + command;
            RaiseEntityEvent(new DriverEntityEvent(eventId, null));
            long count = System.Threading.Interlocked.Increment(ref dispatchCount);
            return Map.Key + "/" + eventId + " #" + count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        public bool SelectDevice(int homeDeviceId)
        {
            if (stopped || !events.TryGetValue(homeDeviceId, out var selection)) return false;
            selection.Emit(RoomMap.EventId(homeDeviceId));
            return true;
        }
        public override void Dispose()
        {
            if (stopped)
                return;

            stopped = true;
            capture?.Dispose();
            capture = null;
            base.Dispose();
        }
    }
}

