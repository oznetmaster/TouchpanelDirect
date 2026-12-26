#if NET10_0_OR_GREATER
#nullable disable
#pragma warning disable CS0649
#endif
using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
namespace TouchpanelDirect.Runtime {
    [DataContract]
    internal sealed class TileGrid {
        [DataMember(IsRequired=true)] public int Slot,Press,Visible,Graphic,FirstEvent;
        // Missing PageSize preserves the 3 x 3 handheld contract.
        [DataMember] public int? PageSize;
        internal int Capacity { get {return PageSize??9;} }
        [DataMember] public string Prev,Next;
        [DataMember(IsRequired=true)] public string[] Icons;
        internal void Validate(HashSet<string> used,HashSet<int> events,Dictionary<string,Binding> inputs){
            Mapping.Check(Icons!=null&&Icons.Length>=1&&Icons.Length<=72&&FirstEvent>=1&&FirstEvent<=73-Icons.Length,"Invalid tile range");
            int count=Capacity;
            Mapping.Check(count>=1&&count<=72,"Invalid app page size");
            Mapping.Check(Press>0&&Press<=32769-count&&Visible>0&&Visible<=32769-count&&Graphic>0&&Graphic<=65536-count,"Invalid grid joins");
            if(Prev!=null||Next!=null||Icons.Length>count){
                Mapping.Check(Prev!=Next,"Duplicate or missing paging control");
                foreach(string k in new[]{Prev,Next}){
                    Mapping.Check(k!=null&&k.Length>=2&&(k[0]=='K'||k[0]=='D'),"Invalid paging input");
                    Mapping.Decimal(k.Substring(1),1,32768,"paging control");
                }
            }
            for(int i=0;i<count;i++){
                string key="D"+(Press+i);
                Mapping.Check(!inputs.ContainsKey(key)&&key!=Prev&&key!=Next&&used.Add(key)&&used.Add("D"+(Visible+i))&&used.Add("S"+(Graphic+i)),"Overlapping grid joins");
            }
            for(int i=0;i<Icons.Length;i++){
                string s=Icons[i];
                Mapping.Check(s!=null&&s.Length==12&&Array.TrueForAll(s.ToCharArray(),c=>"0123456789abcdef".IndexOf(c)>=0)&&events.Add(FirstEvent+i),"Invalid icon or duplicate event");
            }
        }
        internal bool Matches(string input){
            int k;
            return input.Length>1&&input[0]=='D'&&int.TryParse(input.Substring(1),out k)&&k>=Press&&k<Press+Capacity;
        }
        internal int Last { get{return (Icons.Length-1)/Capacity;} }
        internal string Url(string host,int index){
            return "http://"+host+":"+ProjectHost.ICON_PORT+"/"+Icons[index]+".png";
        }
    }
}
