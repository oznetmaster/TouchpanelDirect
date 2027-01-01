using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using SimpleWeather;
namespace TouchpanelDirect.Runtime {
    internal sealed class WeatherFeed : IDisposable {
        readonly Installation site;
        readonly Action<string,OutputFrame> report;
        readonly CancellationTokenSource stop=new CancellationTokenSource();
        public WeatherFeed(Installation s,Action<string,OutputFrame> callback){site=s;report=callback;}
        public void Start(string key){

            if(string.IsNullOrWhiteSpace(key)||!site.HasCoordinates){report("Set weather key and coordinates",null);return;}
            report("Loading",null);
            _ = RunAsync(key);
        }
        async Task RunAsync(string key){
            DateTime last=DateTime.MinValue;OutputFrame frame=null;
            var ci=CultureInfo.InvariantCulture;
            while(!stop.IsCancellationRequested){
                int interval=10;
                try{
                    var fields=await FetchAsync(key).ConfigureAwait(false);
                    if(stop.IsCancellationRequested)return;
                    frame=new OutputFrame(site.Map.Outputs,fields);
                    last=DateTime.UtcNow;
                    report(last.ToString("HH:mm:ss",ci)+" UTC "+fields["Weather.Icon"]+" "+string.Join(" ",Array.ConvertAll(site.Map.Outputs,o=>o.Join+"="+frame.Values[o.Join])),frame);
                }catch(Exception e){
                    if(stop.IsCancellationRequested)return;
                    interval=5;
                    if((DateTime.UtcNow-last).TotalMinutes>=45)
                        frame=new OutputFrame(site.Map.Outputs,new Dictionary<string,object>());
                    string error=e.GetType().Name;
                    if(e.InnerException!=null)error+="/"+e.InnerException.GetType().Name;
                    report(error+" retry 5 min "+(last==DateTime.MinValue?"no reading":(DateTime.UtcNow-last).TotalMinutes>=45?"expired":"cached"),frame);
                }
                try{await Task.Delay(TimeSpan.FromMinutes(interval),stop.Token).ConfigureAwait(false);}
                catch(OperationCanceledException){return;}
            }
        }
        async Task<Dictionary<string,object>> FetchAsync(string key){
            using(var client=new WeatherController(key,OpenWeatherService.Free))
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token)){
                deadline.CancelAfter(18000);
                var current=await client.GetCurrentWeatherAsync(site.Latitude,site.Longitude,"metric",deadline.Token).ConfigureAwait(false);
                if(current.Main==null||!current.Main.Temperature.HasValue||current.Weather==null||current.Weather.ID==0)throw new FormatException();
                var wx=current.Weather;
                string desc=wx.Description??wx.Main??"";
                if(desc.Length>0)desc=char.ToUpperInvariant(desc[0])+desc.Substring(1);
                return new Dictionary<string,object>{
                    {"Weather.Available",true},{"Weather.TemperatureC",current.Main.Temperature},
                    {"Weather.Humidity",current.Main.Humidity},{"Weather.Description",desc},
                    {"Weather.Summary",wx.Main},{"Weather.Icon",wx.Icon},{"Weather.ConditionId",wx.ID},
                    {"Weather.Night",(wx.Icon??"").EndsWith("n",StringComparison.Ordinal)},
                    {"Weather.Day",DateTime.UtcNow.AddMinutes(site.Minutes).ToString("ddd",CultureInfo.InvariantCulture)},
                    {"Weather.WindMps",current.Wind==null?null:current.Wind.Speed},
                    {"Weather.Bearing",current.Wind==null?null:current.Wind.Degree},
                    {"Weather.Direction",current.Wind==null?null:current.Wind.WindDirectionShort}
                };
            }
        }
        public void Dispose(){stop.Cancel();}
    }
}
