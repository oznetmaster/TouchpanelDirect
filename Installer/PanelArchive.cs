// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml;

namespace TouchpanelDirect.Setup;

internal sealed record ProjectFile(string Path,string Hash);
internal sealed record PanelArchive(string Project,string Hash,ProjectFile[] Entries,string Model)
{
    internal const long MaxBytes=64*1024*1024;
    internal static PanelArchive Inspect(byte[] bytes){
        if(bytes.Length==0||bytes.Length>MaxBytes)throw new ReviewException("Choose a compiled VTZ up to 64 MiB.");
        using var zip=new ZipArchive(new MemoryStream(bytes,false),ZipArchiveMode.Read);
        var entries=new Dictionary<string,ProjectFile>(StringComparer.OrdinalIgnoreCase);
        string? project=null;
        if(zip.Entries.Count>2048)throw new ReviewException("Too many project files.");
        long total=0;
        foreach(var e in zip.Entries){
            var path=e.FullName;
            if(path.Length>220||!Regex.IsMatch(path,@"\A[A-Za-z0-9_~. ()\[\]@&+/-]+\z")||
                path.TrimEnd('/').Split('/').Any(p=>p.Length==0||p.EndsWith('.')||p.Trim()!=p)||
                ((e.ExternalAttributes>>16)&0xf000)==0xa000||e.Length<0||e.Length>MaxBytes||
                (total+=e.Length)>4*MaxBytes)throw new ReviewException("Unexpected path or size in the VTZ.");
            if(path.EndsWith('/')&&e.Length==0)continue;
            if(path.EndsWith(".vtz",StringComparison.OrdinalIgnoreCase))throw new ReviewException("Nested project archives are unsupported.");
            if(path.EndsWith(".vtx",StringComparison.OrdinalIgnoreCase)&&!path.Contains('/')){
                if(project!=null)throw new ReviewException("Ambiguous project name.");
                project=path[..^4];
                if(!Regex.IsMatch(project,@"\A[A-Za-z0-9_][A-Za-z0-9_ .()-]{0,79}\z")||project.EndsWith('.')||project.EndsWith(' '))
                    throw new ReviewException("The compiled project name is unsupported.");
            }
            using var stream=e.Open();
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer=new byte[65536];int n;long length=0;
            while((n=stream.Read(buffer))!=0){
                if((length+=n)>e.Length)throw new InvalidDataException();
                digest.AppendData(buffer,0,n);
            }
            if(length!=e.Length||!entries.TryAdd(path,new(path,Convert.ToHexString(digest.GetHashAndReset()))))
                throw new ReviewException("Duplicate or incomplete project entry.");
        }
        if(project==null||new[]{"~.Manifest.dat","~.FileInfo.dat","swf/Environment.xml","swf/SmartGraphics.swf","XPanel.ini"}
            .Any(f=>!entries.ContainsKey(f)))throw new ReviewException("Choose a compiled Smart Graphics VTZ with its project manifest.");
        using var env=zip.GetEntry("swf/Environment.xml")!.Open();
        using var reader=XmlReader.Create(env,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,
            XmlResolver=null,MaxCharactersInDocument=MaxBytes});
        var model=reader.ReadToFollowing("PanelType") ? reader.ReadElementContentAsString() : "";
        if(model is not ("TSW-760" or "TSW-560P"))
            throw new ReviewException("Choose a TSW-760 or TSW-560P project.");
        return new(project,Convert.ToHexString(SHA256.HashData(bytes)),entries.Values.ToArray(),model);
    }
}