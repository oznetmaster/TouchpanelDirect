// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using Logging = Crestron.DeviceDrivers.EntityModel.Logging;
using Crestron.DeviceDrivers.EntityModel;
using Crestron.DeviceDrivers.EntityModel.Data;
using Crestron.DeviceDrivers.SDK;
using Crestron.DeviceDrivers.SDK.EntityModel;
using Crestron.DeviceDrivers.SDK.EntityModel.Attributes;
using Crestron.DeviceDrivers.SDK.EntityModel.Data;

[assembly: System.Reflection.AssemblyCopyright("Copyright (c) 2026 Neil Colvin")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]
[assembly: DriverAssemblyEntryPoint(typeof(TouchpanelDirect.EntryPoint))]

namespace TouchpanelDirect
{
    public sealed class EntryPoint : DriverAssemblyEntryPoint
    {
        public override DriverController CreateDriverControllerInstance(DriverControllerCreationArgs args)
        {
            var platform = new Platform(args);
            var root = new ConfigurableDriverEntity(platform.ControllerId, platform, platform.Configuration);
            return new DispatchingDeviceController(root, args, null);
        }
    }

    [EntityDataType(Id="crestron:DeviceUxCategory")]
    public enum Category { Other }

    [EntityDataType(Id="platform:ManagedDevice")]
    public sealed class ManagedRoom
    {
        public const string ModelName = "Touchpanel Direct Room";
        public ManagedRoom(RoomMap map) { SerialNumber = map.Key; Name = "Touchpanel " + map.Location; }
        [EntityProperty] public Category UxCategory => Category.Other;
        [EntityProperty] public string Manufacturer => "Neil Colvin";
        [EntityProperty] public string Model => ModelName;
        [EntityProperty] public string SerialNumber { get; }
        [EntityProperty] public string Name { get; }
    }

    public sealed class Platform : ReflectedAttributeDriverEntity, IDisposable
    {
        private readonly object gate = new object();
        private readonly DataDrivenConfigurationControllerArgs config;
        private volatile Dictionary<string,ManagedRoom> advertised = new Dictionary<string,ManagedRoom>();
        private volatile bool stopped;
        private volatile PanelBridge bridge;
        private readonly Logging.DriverControllerLogger logger;

        private void DebugLog(string message)
        {
            try
            {
                if (logger != null && logger.IsEnabled(ControllerId, Logging.LogEntryLevel.Debug))
                    logger.Log(ControllerId, Logging.LogEntryLevel.Debug, message);
            }
            catch (Exception)
            {
                // Logging is optional. A host logging failure must not disconnect a panel.
            }
        }

        [EntityProperty(Id="panelStatus")]
        public string PanelStatus {get;private set;}="No panels";
        void PublishStatus(PanelBridge origin,string message){
            if(stopped||origin!=bridge||PanelStatus==message)return;
            PanelStatus=message;
            NotifyPropertyChanged("panelStatus",new DriverEntityValue(message));
        }
        public DataDrivenConfigurationController Configuration { get; }

        [EntityProperty(Id="platform:managedDevices", Type=DriverEntityValueType.DeviceDictionary, ItemTypeRef="platform:ManagedDevice", FriendlyName="Managed Rooms")]
        public IDictionary<string,ManagedRoom> ManagedDevices => new Dictionary<string,ManagedRoom>(advertised);
        [EntityProperty(Id="onlineIndicator:isOnline", Type=DriverEntityValueType.Boolean)]
        public bool Online => !stopped && advertised.Count > 0;
        [EntityProperty(Id="readyIndicator:isReady", Type=DriverEntityValueType.Boolean)]
        public bool Ready => Online;

        public Platform(DriverControllerCreationArgs args) : base(DriverController.RootControllerId)
        {
            logger = args.Logger;
            var resources = DriverImplementationResources.FromCreationArgs(args, typeof(EntryPoint), "TouchpanelDirect.json");
            config = DataDrivenConfigurationControllerArgs.FromResources(args, resources, ControllerId);
            Configuration = new DelegateDataDrivenConfigurationController(config, Apply, null, null);
        }

        private ConfigurableDriverEntity CreateRoom(RoomMap map, PanelBridge panels)
        {
            var room = new Room(map, panels);
            var definition = new ConfigurationStepsDefinition {
                Items=new List<ConfigurationItemDefinition>(), Steps=new List<ConfigurationStepDefinition>()
            };
            var args = new DataDrivenConfigurationControllerArgs(ManagedRoom.ModelName, map.Key, definition,
                Enumerable.Empty<KeyValuePair<string,IList<ConfigurationItemDefinition>>>(),
                config.ConditionLookup, config.TransformationLookup, config.Logger);
            var controller = new DelegateDataDrivenConfigurationController(args, (action, step, values) => null, null, null);
            return new ConfigurableDriverEntity(map.Key, room, controller);
        }

        private static ConfigurationItemErrors Error(string message) =>
            new ConfigurationItemErrors(new Dictionary<string,string> { ["RoomMap"]=message }, message);

        private ConfigurationItemErrors Apply(DataDrivenConfigurationController.ApplyConfigurationAction action,
            string step, IDictionary<string,DriverEntityValue?> values)
        {
            if (action == DataDrivenConfigurationController.ApplyConfigurationAction.ClearValues) return null;
            lock (gate)
            {
                if (stopped) return Error("Platform stopped.");
                if (values == null || !values.TryGetValue("RoomMap", out var raw) || !raw.HasValue)
                    return Error("Room map is required.");
                RoomMap[] maps;
                try { maps = RoomMap.Parse(raw.Value.GetValue<string>()); }
                catch (FormatException ex) { return Error(ex.Message); }
                var retained = maps.SelectMany(m => m.RetainedNames).ToArray();
                if (retained.Length != 0 && retained.Except(TouchpanelDirect.Runtime.Mapping.ControlEvents().Concat(Enumerable.Range(1, 72).Select(RoomMap.AppEvent))).Any())
                    return Error("Unrecognised retained control.");
                var byKey = maps.ToDictionary(m => m.Key);
                // Never silently detach a commissioned room or replace its existing events.
                foreach (var child in SubControllers)
                    if (!byKey.TryGetValue(child.ControllerId, out var map) ||
                        !((Room)child.Entity).Map.Devices.SequenceEqual(map.Devices))
                        return Error("Changing or removing an existing room needs explicit migration.");

                bool diagnostics = values.TryGetValue("EnableDiagnostics", out var logSetting) &&
                    logSetting.HasValue && logSetting.Value.GetValue<bool>();
                string Setting(string id)=>values.TryGetValue(id,out var v)&&v.HasValue?v.Value.GetValue<string>():null;
                string plan=Setting("PanelSetup"),web=Setting("WebToken"),wx=Setting("WeatherKey");
                if(bridge==null && plan==null) PublishStatus(null,"No panels configured ("+values.Count+" settings)");
                bool replace=plan!=null&&(bridge==null||!bridge.Same(plan,web,wx));
                PanelBridge candidate=null;
                if(replace&&!string.IsNullOrWhiteSpace(plan)&&plan!="[]"){
                    try{candidate=new PanelBridge(plan,web,wx,maps,s=>PublishStatus(candidate,s));}
                    catch(Exception ex){
                        string msg="Invalid panel configuration ("+ex.GetType().Name+").";
                        PublishStatus(bridge,msg);
                        return Error(msg);
                    }
                }
                bool incremental;
                try
                {
                    incremental = candidate != null && bridge != null &&
                        maps.All(m => advertised.ContainsKey(m.Key)) && bridge.TryUpdateProfiles(candidate);
                }
                catch (System.Net.Sockets.SocketException)
                {
                    candidate?.Dispose();
                    return Error("Go project port unavailable. Existing profiles retained.");
                }
                if (incremental)
                {
                    candidate.Dispose(); // Validation only. No listeners were started on the proposed bridge.
                    replace = false;
                }
                var effective = replace ? candidate : bridge;

                var existing = SubControllers.Select(c => (Room)c.Entity).ToArray();
                var additions = maps.Where(m => !advertised.ContainsKey(m.Key))
                    .Select(m => CreateRoom(m, effective)).ToArray();
                if (additions.Length != 0) {
                var next = maps.ToDictionary(m => m.Key, m => new ManagedRoom(m));
                UpdateSubControllers(additions, null);
                // Home must see the transition to Running after subcontroller registration.
                // An empty wizard on its own leaves SDK 30 children NotConfigured.
                foreach (var child in additions)
                    child.Configuration.ApplyConfiguration(new Dictionary<string,string>());
                advertised = next;
                NotifyPropertyChanged("platform:managedDevices", CreateValueForEntries(ManagedDevices));
                NotifyPropertyChanged("onlineIndicator:isOnline", new DriverEntityValue(Online));
                NotifyPropertyChanged("readyIndicator:isReady", new DriverEntityValue(Ready));
                }
                if(replace){
                    var old=bridge;bridge=null;old?.Dispose();
                    bridge=candidate;
                    try{
                        if (candidate != null)
                        {
                            candidate.DebugLog = DebugLog;
                            candidate.Start(SubControllers.Select(c => (Room)c.Entity));
                        }
                        else PublishStatus(null,"No panels");
                    }catch(Exception ex){
                        bridge=null;candidate?.Dispose();
                        PublishStatus(null,"Listener failed "+ex.GetType().Name);
                        return Error(PanelStatus);
                    }
                }
                bridge?.SetDiagnostics(diagnostics);
                // Update in place only after validation and listener startup have succeeded.
                foreach (var room in existing)
                {
                    var revised = byKey[room.Map.Key];
                    if (replace || incremental || room.Map.Mode != revised.Mode || room.Map.Retained != revised.Retained)
                        room.ApplyControls(revised, effective);
                }
                return null;
            }
        }

        public override void Dispose()
        {
            lock (gate)
            {
                if (stopped) return;
                stopped = true;
                bridge?.Dispose();
                foreach (var c in SubControllers) ((Room)c.Entity).Dispose();
                advertised = new Dictionary<string,ManagedRoom>();
                base.Dispose();
            }
        }
    }
}
