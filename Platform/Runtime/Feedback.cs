#if NET10_0_OR_GREATER
#nullable disable
#pragma warning disable CS0649
#endif
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Serialization;

namespace TouchpanelDirect.Runtime {
    // Typed feedback data is independent of the weather provider and CIP transport.
    [DataContract]
    internal sealed class OutputMap {
        [DataMember(IsRequired=true)] public string Field;
        [DataMember(IsRequired=true)] public string Join;
        [DataMember] public double? Scale;
        [DataMember] public double Offset;
        [DataMember] public string Suffix;
        [DataMember] public string Prefix;
        [DataMember] public int Decimals;
        [DataMember] public int Limit;
        [DataMember] public int Font;
        [DataMember] public string Color;
        [DataMember] public string Modes;
        [DataMember] public string Missing;
        internal int Number;
        internal char Kind;
        readonly static string[] text={"Media.Icon","Media.Time","Media.Status","Media.App","Media.State","Media.Title","Media.Detail","Weather.Description","Weather.Summary","Weather.Day","Weather.Direction","Weather.Icon"};
        readonly static string[] numeric={"Media.Progress","Media.Elapsed","Media.Duration","Weather.TemperatureC","Weather.Humidity","Weather.WindMps","Weather.Bearing","Weather.ConditionId"};
        Dictionary<string,int> lookup;
        internal void Validate(){
            Mapping.Check(!string.IsNullOrEmpty(Join)&&Join.Length>=2&&"ASD".Contains(Join.Substring(0,1)),"Invalid feedback join");
            Kind=Join[0];Number=Mapping.Decimal(Join.Substring(1),1,Kind=='D'?32768:65535,"output join");
            Mapping.Check(Join==Kind+Number.ToString(CultureInfo.InvariantCulture),"Noncanonical join");
            bool num=Array.IndexOf(numeric,Field)>=0;
            Mapping.Check(Font==0||(Kind=='S'&&Field!=null&&Field.StartsWith("Media.",StringComparison.Ordinal)&&Font>=9&&Font<=40),"Invalid playback font");
            Mapping.Check(Color==null||(Color.Length==6&&Array.TrueForAll(Color.ToCharArray(),Uri.IsHexDigit)),"Invalid text colour");
            bool flag=Field=="Media.HasIcon"||Field=="Media.Timed"||Field=="Media.Available"||Field=="Weather.Available"||Field=="Weather.Night";
            Mapping.Check(Kind=='D'?flag:(num||Array.IndexOf(text,Field)>=0)&&(Kind=='S'||num||Modes!=null),"Wrong feedback type or field");
            Mapping.Check(Decimals>=0&&Decimals<=3&&Limit>=0&&Limit<=48&&Math.Abs(Scale??1)<=10000&&Math.Abs(Offset)<=65535,"Invalid feedback format");
            foreach(string s in new[]{Prefix,Suffix,Missing})if(s!=null)Mapping.Check(s.Length<=48&&Array.TrueForAll(s.ToCharArray(),c=>c>=32&&c<127),"Use short ASCII text");
            if(Kind=='A'&&Missing!=null)Mapping.Decimal(Missing,-32768,65535,"missing mode");
            if(Modes==null)return;
            Mapping.Check(Kind=='A'&&Modes.Length<=2000,"Expected analog mode map");
            lookup=new Dictionary<string,int>();
            foreach(string pair in Modes.Split(',')){
                var parts=pair.Split('=');
                Mapping.Check(parts.Length==2&&parts[0].Length>0&&!lookup.ContainsKey(parts[0]),"Invalid or duplicate mode");
                lookup.Add(parts[0],Mapping.Decimal(parts[1],0,65535,"mode"));
            }
            Mapping.Check(lookup.ContainsKey("*"),"Include a fallback mode (*)");
        }
        internal string Format(IDictionary<string,object> values){
            var ci=CultureInfo.InvariantCulture;object raw;
            if(!values.TryGetValue(Field,out raw)||raw==null)return Missing??(Kind=='S'?"--":"0");
            if(Kind=='D')return (bool)raw?"1":"0";
            string s=Convert.ToString(raw,ci);
            if(lookup!=null){int mode;return (lookup.TryGetValue(s,out mode)?mode:lookup["*"]).ToString(ci);}
            if(!(raw is string)){
                double x=Convert.ToDouble(raw,ci)*(Scale??1)+Offset;
                if(Kind=='A')x=Math.Max(-32768,Math.Min(65535,x));
                int digits=Kind=='A'?0:Decimals;
                s=Math.Round(x,digits,MidpointRounding.AwayFromZero).ToString("F"+digits,ci);
            }
            if(Kind=='A')return s;
            s=Prefix+s+Suffix;
            int length=Limit==0?48:Limit;
            return s.Length<=length?s:s.Substring(0,length);
        }
    }
    internal sealed class OutputFrame {
        // Build entirely on the worker before publishing to the single CIP writer.
        internal readonly Dictionary<string,string> Values=new Dictionary<string,string>();
        internal readonly IDictionary<string,object> Fields;
        internal OutputFrame(OutputMap[] outputs,IDictionary<string,object> fields){
            Fields=new Dictionary<string,object>(fields);foreach(var o in outputs)Values.Add(o.Join,o.Format(Fields));
        }
        internal int Value(string join){
            string v;return Values.TryGetValue(join,out v)?int.Parse(v,CultureInfo.InvariantCulture):0;
        }
    }
}
