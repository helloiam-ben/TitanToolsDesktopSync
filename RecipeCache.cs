using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TitanToolsDesktopSync {
    internal sealed class SkillReportRow {
        public string character {get;set;}
        public int profession {get;set;}
        public int skill {get;set;}
        public int max {get;set;}
        public long seen {get;set;}
    }

    internal sealed partial class RecipeCache {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly HashSet<int> SupportedProfessions = new HashSet<int> {129,164,165,171,182,185,186,197,202,333,356,393};
        private static readonly Regex Start = new Regex(@"^[ \t]*TitanToolsProfessionCache[ \t]*=", RegexOptions.Multiline);
        private static readonly Regex Token = new Regex(@"\G\s*(?:""((?:[^""\\]|\\[\s\S])*)""|(-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)|(true|false|nil)\b|([={}\[\],;]))");
        private static readonly Regex Name = new Regex(@"\A[\p{L}\p{M}0-9 .’'-]{1,100}\z");
        private readonly string source;
        private Dictionary<object,object> recipeCache;
        internal readonly long SnapshotAt;

        internal RecipeCache(string path, bool waitForStable) {
            var before = new FileInfo(path);
            if (!before.Exists || !String.Equals(before.Name, "TitanTools.lua", StringComparison.OrdinalIgnoreCase)
                || !String.Equals(before.Directory.Name, "SavedVariables", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose TitanTools.lua in your WoW account’s SavedVariables folder.");
            if (before.Length > 32 * 1024 * 1024) throw new InvalidDataException("The TitanTools save exceeds 32 MB.");
            long length = before.Length;
            DateTime stamp = before.LastWriteTimeUtc;
            if (waitForStable && (DateTime.UtcNow - stamp).TotalSeconds < 10) throw new IOException("Waiting for WoW to finish saving. The next check will retry.");
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
                bytes = new byte[(int)length];
                int offset = 0;
                while (offset < bytes.Length) {
                    int count = stream.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) throw new IOException("WoW is writing the file. The next check will retry.");
                    offset += count;
                }
                if (stream.ReadByte() != -1) throw new IOException("WoW is writing the file. The next check will retry.");
            }
            var after = new FileInfo(path);
            if (after.Length != length || after.LastWriteTimeUtc != stamp) throw new IOException("WoW is writing the file. The next check will retry.");
            SnapshotAt = new DateTimeOffset(stamp).ToUnixTimeMilliseconds();
            source = Utf8.GetString(bytes);
        }

        private Dictionary<object,object> ReadRecipes() {
            if (recipeCache != null) return recipeCache;
            Match first = Start.Match(source);
            if (!first.Success) throw new InvalidDataException("The save has no TitanTools profession cache.");
            var cache = new Parser(source, first.Index + first.Length).ReadTable(0);
            if (AsLong(Get(cache,"version")) != 1) throw new InvalidDataException("This TitanTools cache version is unsupported.");
            return recipeCache = cache;
        }

        internal sealed class Character {
            internal string Id, Name;
            public override string ToString() { return Name; }
        }

        internal Character[] Characters() {
            if (!Start.IsMatch(source)) return new Character[0];
            return Table(ReadRecipes(),"owners").Where(p => p.Key is string && !String.IsNullOrWhiteSpace(Text(AsTable(p.Value),"name")))
                .Select(p => new Character {Id=(string)p.Key,Name=Text(AsTable(p.Value),"name")})
                .OrderBy(c => c.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        private static Dictionary<string,Ownership> ReadOwnership(Dictionary<object,object> cache, Dictionary<object,object> owner, string ownerName) {
            var ownership = new Dictionary<string,Ownership>();
            foreach (var raw in Table(cache,"ownership").Values) {
                var item = AsTable(raw);
                string name = Key(Text(item,"name"));
                if (name.Length==0) continue;
                Ownership saved;
                if (!ownership.TryGetValue(name,out saved)) ownership[name]=saved=new Ownership();
                long revision=AsLong(Get(item,"revision"));
                if (revision>saved.Revision) { saved.Revision=revision; saved.Ids=Table(item,"ids"); }
                foreach(var revoked in Table(item,"revoked")) {
                    long prior=AsLong(Get(saved.Revoked,revoked.Key));
                    saved.Revoked[revoked.Key]=Math.Max(prior,AsLong(revoked.Value));
                }
            }
            var ownReport=AsTable(Get(owner,"ownership"));
            ownership[Key(ownerName)]=ownReport.Count==0 ? null : new Ownership {Ids=Table(ownReport,"ids"),Revoked=Table(ownReport,"revoked")};
            return ownership;
        }

        private static Dictionary<object,object> ReadOwner(Dictionary<object,object> cache, string ownerId) {
            var owner = AsTable(Get(Table(cache,"owners"),ownerId));
            if (String.IsNullOrWhiteSpace(Text(owner,"name"))) throw new InvalidDataException("The selected character is missing from the save.");
            return owner;
        }

        internal string Export(string ownerId, out int count, bool includeGuildCache = true, bool allowEmpty = false) {
            var cache = ReadRecipes();
            var owner = ReadOwner(cache,ownerId);
            string ownerName = Text(owner,"name");
            var ownership = ReadOwnership(cache,owner,ownerName);
            var selected = new Dictionary<string,Row>();
            foreach(var entry in Table(owner,"professions")) Add(selected,ownership,ownerName,entry,3);
            if(includeGuildCache) {
                foreach(var player in Table(cache,"received")) foreach(var entry in AsTable(player.Value)) Add(selected,ownership,player.Key as string,entry,2);
                foreach(var player in Table(cache,"relayed")) foreach(var entry in AsTable(player.Value)) Add(selected,ownership,Text(AsTable(entry.Value),"name"),entry,1);
            }
            count=selected.Count;
            if (count==0) {
                if (allowEmpty) return null;
                throw new InvalidDataException("No supported recipe lists are saved yet. Open a profession in WoW and let WoW save the file.");
            }
            if (count>2048) throw new InvalidDataException("The snapshot exceeds the Tracker’s recipe-list limit.");
            string text="TitanTools\tGuildRecipes\t1\n"+String.Join("\n",selected.Values.Select(r=>r.Name+"\t"+r.Profession+"\t"+r.Ids).OrderBy(s=>s,StringComparer.Ordinal));
            byte[] bytes=Utf8.GetBytes(text);
            if(bytes.Length>400000) throw new InvalidDataException("The snapshot exceeds the Tracker’s upload size limit.");
            return "TitanTools.GuildRecipes.2."+Checksum(bytes)+"."+Convert.ToBase64String(bytes);
        }

        internal SkillReportRow[] ExportSkills(string ownerId, bool includeGuildCache = true) {
            var cache = ReadRecipes();
            var owner = ReadOwner(cache,ownerId);
            string ownerName = Text(owner,"name"), ownerKey = Key(ownerName);
            var ownership = ReadOwnership(cache,owner,ownerName);
            var reports = new List<SkillReportRow>();
            AddSkills(reports,ownership,ownerName,Text(owner,"skills"),AsLong(Get(owner,"skillsSeen")));
            if (includeGuildCache) {
                var newest = new Dictionary<string,Dictionary<object,object>>();
                foreach (var row in Table(cache,"skills").Values.Select(AsTable)) {
                    string key = Key(Text(row,"name"));
                    if (key.Length==0 || key==ownerKey) continue;
                    Dictionary<object,object> previous;
                    if (!newest.TryGetValue(key,out previous) || AsLong(Get(row,"seen"))>AsLong(Get(previous,"seen"))) newest[key]=row;
                }
                foreach (var row in newest.Values)
                    AddSkills(reports,ownership,Text(row,"name"),Text(row,"csv"),AsLong(Get(row,"seen")));
            }
            if (reports.Count>2048) throw new InvalidDataException("The snapshot exceeds the Tracker’s profession skill limit.");
            return reports.OrderBy(row=>Key(row.character),StringComparer.Ordinal).ThenBy(row=>row.profession).ToArray();
        }

        private static void AddSkills(List<SkillReportRow> reports, Dictionary<string,Ownership> ownership, string name, string csv, long seen) {
            name = name.Trim();
            if (csv.Length==0 || csv.Length>4096 || !Name.IsMatch(name) || !Char.IsLetterOrDigit(name[0])
                || seen<=0 || seen>DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds()) return;
            Ownership current;
            ownership.TryGetValue(Key(name),out current);
            var rows = new List<SkillReportRow>();
            var professions = new HashSet<int>();
            foreach (var entry in csv.Split(',')) {
                var parts = entry.Split(':');
                int profession, skill, max;
                if (parts.Length!=3 || !Int32.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out profession)
                    || !Int32.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out skill)
                    || !Int32.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out max)
                    || profession<1 || !professions.Add(profession) || skill<1 || skill>max || max>10000) return;
                if (!SupportedProfessions.Contains(profession) || current!=null && !Object.Equals(Get(current.Ids,(long)profession),true)) continue;
                rows.Add(new SkillReportRow {character=name,profession=profession,skill=skill,max=max,seen=seen*1000});
            }
            reports.AddRange(rows);
        }

        private static void Add(Dictionary<string,Row> selected, Dictionary<string,Ownership> ownership, string name, KeyValuePair<object,object> entry, int priority) {
            long rawId=AsLong(entry.Key);
            if(rawId>Int32.MaxValue || !SupportedProfessions.Contains((int)rawId)) return;
            int profession=(int)rawId;
            var record=AsTable(entry.Value);
            long revision=AsLong(Get(record,"revision"));
            Ownership current;
            if (ownership.TryGetValue(Key(name),out current) && current!=null &&
                (!Object.Equals(Get(current.Ids,rawId),true) || revision<=AsLong(Get(current.Revoked,rawId)))) return;
            var idsTable=Table(record,"ids");
            if(idsTable.Count==0) return;
            if(idsTable.Count>2048 || revision<=0 || String.IsNullOrEmpty(name) || !Name.IsMatch(name))
                throw new InvalidDataException("The save contains an invalid recipe list.");
            long[] ids=idsTable.OrderBy(p=>AsLong(p.Key)).Select(p=>AsLong(p.Value)).ToArray();
            for(int i=0;i<ids.Length;i++) if(ids[i]<=0 || ids[i]>Int32.MaxValue || (i>0 && ids[i]<=ids[i-1]))
                throw new InvalidDataException("The save contains invalid recipe IDs.");
            string csv=String.Join(",",ids.Select(id=>id.ToString(CultureInfo.InvariantCulture)));
            if(Checksum(Utf8.GetBytes(csv))!=Text(record,"digest")) throw new InvalidDataException("The saved recipe list failed its integrity check.");
            string key=Key(name)+":"+profession;
            Row previous;
            if(selected.TryGetValue(key,out previous) && (previous.Priority>priority || (previous.Priority==priority && previous.Revision>=revision))) return;
            selected[key]=new Row {Name=name,Profession=profession,Ids=csv,Priority=priority,Revision=revision};
        }

        private sealed class Ownership {
            internal long Revision;
            internal Dictionary<object,object> Ids = new Dictionary<object,object>(), Revoked = new Dictionary<object,object>();
        }
        private sealed class Row { internal string Name, Ids; internal int Profession, Priority; internal long Revision; }
        private static string Key(string value) { return value==null ? "" : Regex.Replace(value.Normalize().Trim().ToLowerInvariant(), "[ -]+", " "); }
        private static string Checksum(byte[] bytes) {
            long hash=0;
            foreach (byte value in bytes) hash=(hash*131+value)%2147483647;
            return hash.ToString(CultureInfo.InvariantCulture);
        }
        private static long AsLong(object value) { return value is long ? (long)value : 0L; }
        private static Dictionary<object,object> AsTable(object value) { return value as Dictionary<object,object> ?? new Dictionary<object,object>(); }
        private static object Get(Dictionary<object,object> table, object key) {
            object value; return table.TryGetValue(key,out value) ? value : null;
        }
        private static Dictionary<object,object> Table(Dictionary<object,object> table, object key) { return AsTable(Get(table,key)); }
        private static string Text(Dictionary<object,object> table, object key) {
            object value=Get(table,key);
            return value is string ? (string)value : value is long ? ((long)value).ToString(CultureInfo.InvariantCulture) : "";
        }

        private sealed class Parser {
            private readonly string source;
            private int offset, tokens;
            private Match token;
            internal Parser(string source, int offset) { this.source=source; this.offset=offset; Next(); }
            private string Symbol { get { return token.Groups[4].Value; } }
            private void Next() {
                token=Token.Match(source,offset);
                if(!token.Success || ++tokens>600000) throw new InvalidDataException("Unsupported or incomplete TitanTools save.");
                offset=token.Index+token.Length;
            }
            private void Eat(string symbol) {
                if(Symbol!=symbol) throw new InvalidDataException("Unexpected TitanTools save delimiter.");
                Next();
            }
            internal Dictionary<object,object> ReadTable(int depth, ISet<string> selected = null) {
                if(depth>20) throw new InvalidDataException("The TitanTools cache is too deeply nested.");
                Eat("{");
                var values=new Dictionary<object,object>();
                long position=1;
                while(Symbol!="}") {
                    object key;
                    if(Symbol=="[") { Eat("["); key=Value(depth+1); Eat("]"); Eat("="); }
                    else key=position++;
                    if(!(key is string || key is long) || values.ContainsKey(key)) throw new InvalidDataException("Invalid or duplicate TitanTools cache key.");
                    if(selected == null || key is string && selected.Contains((string)key)) values[key]=Value(depth+1);
                    else SkipValue(depth+1);
                    if(Symbol=="," || Symbol==";") Next();
                    else if(Symbol!="}") throw new InvalidDataException("Missing TitanTools field delimiter.");
                }
                if(depth!=0) Next();
                return values;
            }
            private void SkipValue(int depth) {
                if(depth>20) throw new InvalidDataException("The TitanTools cache is too deeply nested.");
                if(Symbol=="{") {
                    Eat("{");
                    while(Symbol!="}") {
                        if(Symbol=="[") { Eat("["); SkipValue(depth+1); Eat("]"); Eat("="); }
                        SkipValue(depth+1);
                        if(Symbol=="," || Symbol==";") Next();
                        else if(Symbol!="}") throw new InvalidDataException("Missing TitanTools field delimiter.");
                    }
                    Eat("}");
                } else {
                    if(Symbol.Length>0) throw new InvalidDataException("Unsupported TitanTools cache value.");
                    Next();
                }
            }
            private object Value(int depth) {
                if(Symbol=="{") return ReadTable(depth);
                object result;
                if(token.Groups[1].Success) result=Regex.Replace(token.Groups[1].Value,@"\\(\d{1,3}|[\s\S])",DecodeEscape);
                else if(token.Groups[2].Success) {
                    long n; result=Int64.TryParse(token.Groups[2].Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out n) ? (object)n : token.Groups[2].Value;
                } else if(token.Groups[3].Success) result=token.Groups[3].Value=="nil" ? null : (object)(token.Groups[3].Value=="true");
                else throw new InvalidDataException("Unsupported TitanTools cache value.");
                Next();return result;
            }
            private static string DecodeEscape(Match match) {
                string e=match.Groups[1].Value;
                int n;
                if(Int32.TryParse(e,out n) && n<=255) return ((char)n).ToString();
                switch(e) {
                    case "a": return "\a"; case "b": return "\b"; case "f": return "\f"; case "n": return "\n";
                    case "r": return "\r"; case "t": return "\t"; case "v": return "\v"; case "\n": return "\n";
                    case "\"": case "'": case "\\": return e;
                    default: throw new InvalidDataException("Unsupported TitanTools string escape.");
                }
            }
        }
    }
}
