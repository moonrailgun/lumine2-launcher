using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Lumine {
// Offline composition for a non-activating window. Windows normally delivers
// its IME to the foreground game; the HUD must never take that focus.
internal sealed class Pinyin {
    static readonly Lazy<Dictionary<string,List<string>>> table=new Lazy<Dictionary<string,List<string>>>(Load);
    string syllable="";
    int page;
    const int PageSize=5;
    static Dictionary<string,List<string>> Load(){
        var result=new Dictionary<string,List<string>>(StringComparer.Ordinal);
        using(var raw=Storage.Resource("pinyin.gz"))
        using(var stream=new GZipStream(raw,CompressionMode.Decompress))
        using(var reader=new StreamReader(stream,Encoding.UTF8)){
            string line;
            while((line=reader.ReadLine())!=null){
                string[] parts=line.Split(' ');List<string> entries;
                if(!result.TryGetValue(parts[1],out entries)){entries=new List<string>();result[parts[1]]=entries;}
                if(parts[0]=="p")entries.Add(parts[2]);
                else foreach(char ch in parts[2])entries.Add(ch.ToString());
            }
        }
        return result;
    }
    public string Letters{get{return syllable;}}
    public void Clear(){syllable="";page=0;}
    public void Add(char c){if(syllable.Length<32){syllable+=c;page=0;}}
    public void Back(){if(syllable.Length>0)syllable=syllable.Substring(0,syllable.Length-1);page=0;}
    List<string> Candidates(){
        List<string> entries;
        return table.Value.TryGetValue(syllable,out entries)?entries:new List<string>();
    }
    public void Next(int steps){
        int count=Candidates().Count;
        if(count==0)return;
        int pages=(count+PageSize-1)/PageSize;
        page=(page+steps+pages)%pages;
    }
    public string Select(int number){
        var values=Candidates();
        int index=page*PageSize+number;
        if(index<0||index>=values.Count)return null;
        string value=values[index];Clear();return value;
    }
    public string Preview(){
        if(syllable.Length==0)return "";
        var items=Candidates().Skip(page*PageSize).Take(PageSize).Select((s,i)=>(i+1)+" "+s).ToArray();
        return syllable+"   "+(items.Length>0?String.Join("   ",items):"逐字输入或粘贴");
    }
}
}

