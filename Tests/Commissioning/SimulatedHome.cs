// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.Text.Json;
using Crestron.DeviceDrivers.EntityModel;
using Crestron.DeviceDrivers.EntityModel.Data;
using CrestronHomeDevTools;
using TouchpanelDirect;

// Only the processor-side HTTP/RPC boundary is simulated. No network or credentials.
sealed class SimulatedHome(DriverController platform, int[] locations, string model, string version) : IConfigurationConnection
{
    const string Commission = "cp.platformController:commissionManagedDevice";
    const string Move = "cp.deviceConfiguration:setLocation";
    const string Begin = "cp.driverConfiguration:getFirstConfigurationStep";
    const string VersionKey = "cp.driverInformation:version";
    public const int Parent = 41;
    public DriverController Driver = platform;
    public bool DropResponse;
    public bool WrongLocation;
    public bool NumericIds, Unloaded;
    public int RoomOffset;
    public int Commissions, Entries, MapWrites;
    public bool Bound, ReadyBound;
    const string Apply="cp.driverConfiguration:applyConfiguration";
    string Map => Driver.GetAllConfigurationValues(DriverController.RootControllerId).ConfigurationSettings["RoomMap"];
    private readonly Dictionary<int,(string Key, string Name, int Location)> installed = [];
    private readonly HashSet<int> entered = [];
    private Dictionary<string,DriverEntityValueDictionary> Descriptors() =>
        Driver.GetState(DriverController.RootControllerId).PropertyValues["platform:managedDevices"]
            .GetValueAsDictionary<DriverEntityValueDictionary>();
    private static JsonElement Json(object item) => JsonSerializer.SerializeToElement(item);
    private DeviceInfo Root() => new() {
        Id=Parent, Model=model, Commands=[Commission,Apply],
        PropertyValues=new() {
            ["cp.driverConfiguration:isConfigured"]=Json(true),
            ["cp.driverConfiguration:driverLoadingStatus"] = Json("Loaded"),
            ["onlineIndicator:isOnline"] = Json(true),
            ["readyIndicator:isReady"] = Json(true),
            ["cp.driverConfiguration:configurationItems"]=Json(new[]{new{Id="RoomMap",Value=new{CurrentValue=Map}}}),
            [VersionKey]=Json(version),
            ["cp.driverConfiguration:supportsUnloadReloadDriver"]=Json(true),
            ["cp.driverConfiguration:swapDriverRequiresReboot"]=Json(false),
            // Both lists survive placement on MC4-R. The extended list supplies Model.
            ["platform:managedDevices"]=Json(Descriptors().Select(m => new {Id=m.Key})),
            ["cp.platformController:managedDevicesExtended"]=Json(Descriptors()
                .Select(m => new {Id=m.Key, Name=m.Value["name"].GetValue<string>(),
                    Model=m.Value["model"].GetValue<string>(),SerialNumber=m.Value["serialNumber"].GetValue<string>()}))
        }
    };

    public void Relocate(int id, int location, string name) => installed[id]=(installed[id].Key,name,location);

    private DeviceInfo Child(int id)
    {
        var item=installed[id];
        var properties=Driver.GetState(item.Key).PropertyValues;
        var running=Driver.GetStatus(item.Key).ToString()=="Running";
        return new DeviceInfo {
            Id=id, ParentDeviceId=Parent, ManagedDeviceId=NumericIds?id.ToString():item.Key, Model=Descriptors()[item.Key]["model"].GetValue<string>(), Name=item.Name,
            LocationId=item.Location, Commands=[Begin,Move], PropertyValues=new() {
                [VersionKey]=Json(version), ["cp.driverConfiguration:isConfigured"]=Json(running),
                ["homeLocationId"]=Json((item.Location+RoomOffset).ToString()),
                ["cp.driverConfiguration:driverLoadingStatus"]=Json(Unloaded?"Unloaded":"Loaded"),
                ["onlineIndicator:isOnline"]=Json(properties["onlineIndicator:isOnline"].GetValue<bool>() && running),
                ["readyIndicator:isReady"]=Json(properties["readyIndicator:isReady"].GetValue<bool>() && running && entered.Contains(id))
            }
        };
    }

    public Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        object response;
        if (path=="v2/Locations")
            response=locations.Select(id=>new ProcessorLocation(id,"Test "+id,"Room")).ToArray();
        else if (path=="v2/Devices")
        {
            var all=installed.Keys.ToDictionary(id=>id.ToString(),Child);
            all.Add(Parent.ToString(),Root());
            response=all;
        }
        else if(path.StartsWith("v2/Devices/",StringComparison.Ordinal))
        {
            int id=int.Parse(path.Split('/').Last());
            response=id==Parent?Root():Child(id);
        }
        else throw new NotSupportedException(path);
        return Task.FromResult(Json(response).Deserialize<T>());
    }

    public Task<T?> ExecuteResourceCommandAsync<T>(string resourcePath,string commandName,object? parameters=null,CancellationToken cancellationToken=default)
    {
        if(resourcePath!="v2/Programming")throw new NotSupportedException();
        var data=Json(parameters!);
        object result=commandName switch {
            "cp.programming:getProgrammableEntitiesWithEvents"=>installed.Where(x=>x.Value.Location==data.GetProperty("locationId").GetInt32()).Select(x=>new{Id=x.Key}).ToArray(),
            "cp.programming:getProgrammableEvents"=>new[]{new{Events=Driver.GetState(installed[data.GetProperty("programmableEntities")[0].GetProperty("Id").GetInt32()].Key).Definition.EventMetadata.Keys.Concat(new[]{"readyIndicator:isReady:OnChanged","readyIndicator:isReady:OffChanged"}).Select(key=>new{EventSource=key}).ToArray()}},
            "cp.programming:getMode"=>new{Type=(Bound || ReadyBound && data.GetProperty("eventInfo").GetProperty("EventSource").GetString()=="readyIndicator:isReady:OffChanged")?"Sequence":"None"},
            _=>throw new NotSupportedException(commandName)
        };
        return Task.FromResult(Json(result).Deserialize<T>());
    }
    public Task<T?> ExecuteAsync<T>(int id, string command, object? parameters=null, CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(command==Apply&&id==Parent){
            MapWrites++;
            Driver.ApplyConfiguration(DriverController.RootControllerId,new Dictionary<string,string>{
                ["RoomMap"]=Json(parameters!).GetProperty("configurationItemValues").GetProperty("RoomMap").GetString()!});
            return Task.FromResult(Json(Array.Empty<string>()).Deserialize<T>());
        }
        if(command==Commission && id==Parent)
        {
            var args=Json(parameters!);
            var key=args.GetProperty("managedDeviceId").GetString()!;
            var name=args.GetProperty("name").GetString()!;
            var location=args.GetProperty("parameters").GetProperty("LocationId").GetInt32();
            if(!locations.Contains(location) || Driver.GetState(key).PropertyValues["homeLocationId"].GetValue<string>()!=location.ToString() ||
                installed.Values.Any(v=>v.Key==key || v.Location==location))
                throw new InvalidDataException("Bad room assignment");
            var child=2000+(++Commissions);
            installed.Add(child,(key,name,WrongLocation?9999:location));
            if(DropResponse) throw new IOException("Simulated reply lost after creation.");
            return Task.FromResult(Json(new {Id=child,CommissioningResult="Success"}).Deserialize<T>());
        }
        if(command==Move && Json(parameters!).GetProperty("locationId").ValueKind==JsonValueKind.Null &&
            installed.Remove(id))
        {
            entered.Remove(id);
            return Task.FromResult(default(T));
        }
        if(command!=Begin || !installed.TryGetValue(id,out var item)) throw new NotSupportedException(command);
        var first=Driver.GetFirstConfigurationStep(item.Key);
        entered.Add(id);
        Entries++;
        return Task.FromResult(first==null ? default : Json(new {first.Id}).Deserialize<T>());
    }
    public Task<OperationResult> WaitForOperationAsync(string id, TimeSpan timeout, CancellationToken cancellationToken=default)
        => throw new NotSupportedException();
    public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
}
