using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace TitanToolsDesktopSync {
    internal static class SecurityChecks {
        private sealed class Endpoint : HttpMessageHandler {
            private readonly string key;
            private readonly bool loot;
            private readonly bool permitted, guildSyncEnabled;
            private readonly string lootResponse;
            private readonly CancellationTokenSource cancelAfterPermission;
            internal int Posts;
            internal Endpoint(string key,bool loot=false,bool permitted=true,CancellationTokenSource cancelAfterPermission=null,bool guildSyncEnabled=true,string lootResponse=null) {
                this.key=key;this.loot=loot;this.permitted=permitted;this.cancelAfterPermission=cancelAfterPermission;
                this.guildSyncEnabled=guildSyncEnabled;this.lootResponse=lootResponse;
            }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation) {
                Assert(request.RequestUri.AbsoluteUri=="https://forever.titan-guild.com.au/api/profession-sync"+(loot?"/loot-history":""),"Unexpected destination");
                Assert(request.Headers.Authorization.Parameter==key && !request.Headers.Contains("Cookie"),"Unexpected credentials");
                if(loot && request.Method==HttpMethod.Get) {
                    Assert(request.Content==null,"Permissions check must not transmit any loot data");
                    if(cancelAfterPermission!=null) cancelAfterPermission.Cancel();
                    var response=new HttpResponseMessage(permitted?HttpStatusCode.NoContent:HttpStatusCode.Forbidden);
                    response.Headers.Add("X-TitanTools-Loot-Review","1");
                    if(guildSyncEnabled) response.Headers.Add("X-TitanTools-Guild-Sync","1");
                    return Task.FromResult(response);
                }
                Assert(request.Method==HttpMethod.Post,"Unexpected upload method");
                if(loot) Assert(request.Headers.Contains("X-TitanTools-Loot-Review"),"Expected protected loot protocol header");
                Posts++;
                string body=request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                Assert(body==(loot?"{\"text\":\"loot envelope\"}":"{\"text\":\"recipe envelope\",\"snapshotAt\":123}") && !body.Contains(key),"Unexpected payload");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                    Content=new StringContent(loot?(lootResponse ?? "{\"added\":1,\"duplicates\":0}"):"{\"saved\":1,\"held\":0,\"unchanged\":0,\"skipped\":[]}",Encoding.UTF8,"application/json")
                });
            }
        }
        private sealed class SkillEndpoint : HttpMessageHandler {
            private readonly string key;
            private readonly HttpStatusCode status;
            private readonly string response;
            internal SkillEndpoint(string key,HttpStatusCode status=HttpStatusCode.OK,string response="{\"saved\":1,\"unchanged\":0,\"skipped\":[]}") {
                this.key=key;this.status=status;this.response=response;
            }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation) {
                Assert(request.RequestUri.AbsoluteUri=="https://forever.titan-guild.com.au/api/profession-sync/skills"
                    && request.Method==HttpMethod.Post,"Unexpected profession skill request");
                Assert(request.Headers.Authorization.Parameter==key && !request.Headers.Contains("Cookie"),"Unexpected profession skill credentials");
                string body=request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                Assert(body=="{\"reports\":[{\"character\":\"Sample Smith\",\"profession\":356,\"skill\":90,\"max\":150,\"seen\":1700000000000}]}"
                    && !body.Contains(key),"Profession skill upload must transmit only the supplied rank report");
                return Task.FromResult(new HttpResponseMessage(status){Content=new StringContent(response,Encoding.UTF8,"application/json")});
            }
        }
        internal static void Assert(bool condition,string message) { if(!condition) throw new InvalidOperationException(message); }
        private static int Main(string[] args) {
            string key="titan_recipe_"+new String('A',43);
            string encrypted=RecipeSync.Protect(key);
            Assert(!encrypted.Contains(key) && RecipeSync.Unprotect(encrypted)==key,"Windows user encryption did not round-trip");
            Assert(RecipeSync.Send("recipe envelope",123,key,new Endpoint(key)).saved==1,"Expected bounded Tracker JSON report");
            Assert(RecipeSync.SendLoot("loot envelope",key,new Endpoint(key,true)).added==1,"Expected loot-only HTTP report");
            var recovered=RecipeSync.SendLoot("loot envelope",key,new Endpoint(key,true,lootResponse:"{\"added\":0,\"duplicates\":1,\"recovered\":1,\"dismissed\":0}"));
            Assert(recovered.duplicates==1 && recovered.recovered==1,"Expected recovered loot to be counted separately");
            var olderTracker=new Endpoint(key,true,guildSyncEnabled:false);
            try { RecipeSync.SendLoot("loot envelope",key,olderTracker); throw new Exception("Unprotected loot upload was accepted."); }
            catch(InvalidDataException) { Assert(olderTracker.Posts==0,"Loot was sent to a Tracker without automatic guild sync support"); }
            var reports=new[]{new SkillReportRow{character="Sample Smith",profession=356,skill=90,max=150,seen=1700000000000}};
            Assert(RecipeSync.SendSkills(reports,key,new SkillEndpoint(key)).saved==1,"Expected an independent skill sync report");
            foreach(var status in new[]{HttpStatusCode.NotFound,HttpStatusCode.MethodNotAllowed})
                Assert(RecipeSync.SendSkills(reports,key,new SkillEndpoint(key,status))==null,"Older Trackers must leave skill sync unavailable");
            Assert(RecipeSync.SendSkills(reports,key,new SkillEndpoint(key,HttpStatusCode.Unauthorized,"{\"error\":\"Sign in with Discord\"}"))==null,
                "An old website sign-in response means the skill route is unavailable");
            try {
                RecipeSync.SendSkills(reports,key,new SkillEndpoint(key,HttpStatusCode.Unauthorized,"{\"error\":\"Device key revoked\"}"));
                throw new Exception("A rejected key was mistaken for an unavailable route.");
            } catch(InvalidDataException error) { Assert(error.Message.Contains("revoked"),"Expected the device key warning"); }
            try {
                RecipeSync.SendSkills(reports,key,new SkillEndpoint(key,HttpStatusCode.OK,"{}"));
                throw new Exception("Unexpected profession skill response was accepted.");
            } catch(InvalidDataException) {}
            CheckReportTimestamps();
            var denied=new Endpoint(key,true,false);
            try { RecipeSync.SendLoot("loot envelope",key,denied); throw new Exception("Device permission was ignored."); }
            catch(InvalidDataException) { Assert(denied.Posts==0,"Loot data was sent despite denied permission"); }
            using(var stop=new CancellationTokenSource()) {
                var cancelled=new Endpoint(key,true,true,stop);
                try { RecipeSync.SendLoot("loot envelope",key,cancelled,stop.Token); throw new Exception("A stopped sync kept uploading."); }
                catch(OperationCanceledException) { Assert(cancelled.Posts==0,"Stopping during permission check still sent loot data."); }
            }
            string tmp=Path.Combine(Path.GetTempPath(),"TitanDesktopFixture-"+Guid.NewGuid().ToString("N"),"SavedVariables");
            Directory.CreateDirectory(tmp);
            string file=Path.Combine(tmp,"TitanTools.lua");
            try {
                string sample="TitanToolsProfessionCache = { [\"version\"]=1, [\"owners\"]={[\"Player-1\"]={[\"name\"]=\"Sample Smith\","+
                    "[\"skills\"]=\"165:240:300,356:90:150,633:55:300\",[\"skillsSeen\"]=1700000000,[\"professions\"]={"+
                    "[165]={[\"revision\"]=100,[\"digest\"]=\""+Digest("2149")+"\",[\"ids\"]={2149}},"+
                    "[356]={[\"revision\"]=100,[\"digest\"]=\""+Digest("33095")+"\",[\"ids\"]={33095}}}}},"+
                    "[\"skills\"]={[\"one\"]={[\"name\"]=\"Guild Gatherer\",[\"csv\"]=\"182:75:150,356:140:300,393:100:300\",[\"seen\"]=1700000100},"+
                    "[\"two\"]={[\"name\"]=\"Guild-Gatherer\",[\"csv\"]=\"356:80:150\",[\"seen\"]=1700000050},"+
                    "[\"own\"]={[\"name\"]=\"sample-smith\",[\"csv\"]=\"356:290:300\",[\"seen\"]=1700000200}},"+
                    "[\"ownership\"]={[\"guild\"]={[\"name\"]=\"Guild Gatherer\",[\"revision\"]=1700000120,[\"ids\"]={[182]=true,[356]=true}}}"+
                    " }\nTitanToolsData={ [\"unrelated\"]=\"Private\" }";
                File.WriteAllText(file,sample,new UTF8Encoding(false));
                var cache=new RecipeCache(file,false);
                Assert(cache.ExportLoot()==null,"A recipe-only cache must never fabricate loot awards");
                int count;
                var envelope=cache.Export("Player-1",out count);
                string payload=Encoding.UTF8.GetString(Convert.FromBase64String(envelope.Split('.')[4]));
                Assert(cache.Characters().Length==1 && count==2 &&
                    payload=="TitanTools\tGuildRecipes\t1\nSample Smith\t165\t2149\nSample Smith\t356\t33095","Supported gathering recipe lists should also be exported");
                var personalSkills=cache.ExportSkills("Player-1",false);
                Assert(personalSkills.Length==2 && personalSkills[1].profession==356 && personalSkills[1].skill==90
                    && personalSkills[1].max==150 && personalSkills[1].seen==1700000000000,"Personal skill rows must include Fishing and omit guild records and Lockpicking");
                var guildSkills=cache.ExportSkills("Player-1");
                Assert(guildSkills.Length==4 && guildSkills[0].profession==182 && guildSkills[1].profession==356
                    && guildSkills[1].skill==140 && guildSkills[1].seen==1700000100000 && guildSkills[3].skill==90,
                    "Collector rows must use the latest guild values, apply ownership and prioritise the owner’s skills");
                const string skillOnly="TitanToolsProfessionCache={[\"version\"]=1,[\"owners\"]={[\"Player-1\"]={[\"name\"]=\"Sample Smith\",[\"skills\"]=\"356:90:150\",[\"skillsSeen\"]=1700000000}}}";
                File.WriteAllText(file,skillOnly,new UTF8Encoding(false));
                var skillOnlyCache=new RecipeCache(file,false);
                Assert(skillOnlyCache.Export("Player-1",out count,allowEmpty:true)==null && count==0 && skillOnlyCache.ExportSkills("Player-1").Length==1,
                    "A skills-only save must still be valid for syncing");
                File.WriteAllText(file,sample.Replace("{2149}","{2150}"));
                try { new RecipeCache(file,false).Export("Player-1",out count); throw new Exception("Tampered saved recipe data was accepted."); }
                catch(InvalidDataException) {}
                File.WriteAllText(file,sample.Replace("[\"version\"]=1","[\"version\"]=unsupported"));
                try { new RecipeCache(file,false).Characters(); throw new Exception("An executable-style nonliteral token was accepted."); }
                catch(InvalidDataException) {}
                const string award="{[\"id\"]=\"fixture-1\",[\"item\"]=\"item:2302:0\",[\"winner\"]=\"Fixture-Titan\",[\"winnerClass\"]=\"DRUID\",[\"winnerLabel\"]=\"Étoile Titan\",[\"reason\"]=\"BIS\",[\"tradedAt\"]=1795736000,[\"started\"]=1795735000,[\"host\"]=\"Host-Titan\",[\"awardedAt\"]=1795735500,[\"awardRevision\"]=0}";
                const string legacy="{[\"item\"]=\"item:2318\",[\"winner\"]=\"Legacy Crafter\"}";
                string history="TitanToolsData = { [\"pending\"]={{[\"secret\"]=\"private\"}},[\"lootHistory\"]={"+award+","+legacy+","+legacy+"},[\"lootImportedHistory\"]={"+award+","+legacy+"},[\"lootDeletedHistory\"]={"+award.Replace("fixture-1","fixture-2")+"}}";
                File.WriteAllText(file,history,new UTF8Encoding(false));
                var data=Convert.FromBase64String(new RecipeCache(file,false).ExportLoot());
                for(int i=0;i<data.Length;i++) data[i]=(byte)((data[i]-37-(i+1)%157)&255);
                const string expected="fixture-1|item:2302:0|Fixture-Titan|DRUID|Étoile Titan|BIS|1795736000|1795735000|Host-Titan||1795735500|0\n|item:2318|Legacy Crafter|||||||||\n|item:2318|Legacy Crafter|||||||||";
                Assert(Encoding.UTF8.GetString(data)=="H|1|"+Digest(expected)+"|"+expected,"Export must match the addon format and contain only valid loot rows");
                File.WriteAllText(file,history.Replace("\"private\"","unsupported()"));
                try { new RecipeCache(file,false).ExportLoot(); throw new Exception("An executable-style loot token was accepted."); }
                catch(InvalidDataException) {}
                if(args.Length==2 && args[0]=="--loot-cache") {
                    string native=new RecipeCache(args[1],false).ExportLoot();
                    if(native==null) Console.WriteLine("Selected save has no eligible loot awards.");
                    else {
                        byte[] bytes=Convert.FromBase64String(native);
                        int lines=1;
                        for(int index=0;index<bytes.Length;index++) if(((bytes[index]-37-(index+1)%157)&255)==10) lines++;
                        Console.WriteLine("Selected save can export "+lines+" loot awards.");
                    }
                } else if(args.Length==3 && args[0]=="--skills-cache") {
                    var source=new RecipeCache(args[1],false);
                    string owner=String.IsNullOrEmpty(args[2]) ? source.Characters().Single().Id : args[2];
                    var skills=source.ExportSkills(owner);
                    Console.WriteLine("Selected save can export "+skills.Length+" profession skills across "+skills.Select(row=>row.character).Distinct().Count()+" characters.");
                    Console.WriteLine("Profession row counts: "+String.Join(", ",skills.GroupBy(row=>row.profession)
                        .OrderBy(group=>group.Key).Select(group=>group.Key+"="+group.Count())));
                } else if(args.Length==2) {
                    string native=new RecipeCache(args[0],false).Export(args[1],out count);
                    using(var sha=System.Security.Cryptography.SHA256.Create()) Console.WriteLine("Native export SHA256 "+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(native))).Replace("-","").ToLowerInvariant());
                }
                Console.WriteLine("Windows cache, DPAPI, upload request and cancellation tests passed.");
                return 0;
            } finally { if(File.Exists(file)) File.Delete(file);Directory.Delete(tmp);Directory.Delete(Directory.GetParent(tmp).FullName); }
        }
        private static void CheckReportTimestamps() {
            const string lastUpload="2026-12-03T04:00:00Z";
            const string oldCheck="2026-12-04T04:00:00Z";
            const string failedCheck="2026-12-04T04:05:00Z";
            const string nextCheck="2026-12-04T04:10:00Z";
            var serializer=new JavaScriptSerializer();
            var upload=DateTimeOffset.Parse(lastUpload,CultureInfo.InvariantCulture);

            var oldClient=new Report{lastSuccess=lastUpload};
            Assert(oldClient.LatestSuccessfulCheckTime()==upload && Setup.ReportHeader(oldClient).EndsWith(upload.ToLocalTime().ToString("g")),
                "Older reports with an upload must still show a timestamp");

            var recent=new Report{lastSuccess=lastUpload,lastCheck=oldCheck,checkedNoChanges=true};
            string oldHeader=Setup.ReportHeader(recent);
            Assert(recent.LatestSuccessfulCheckTime()==DateTimeOffset.Parse(oldCheck,CultureInfo.InvariantCulture),
                "A successful check in a 1.3.0 report should be retained when upgrading");
            recent.PreserveSuccessfulCheck();
            recent.error="The Tracker took too long to reply.";
            recent.FinishCheck(failedCheck,false);
            recent=serializer.Deserialize<Report>(serializer.Serialize(recent));
            Assert(Setup.ReportHeader(recent)==oldHeader && Setup.LastCheckSummary(recent).EndsWith("See sync report")
                && recent.lastCheck==failedCheck && !recent.checkedNoChanges,
                "A failed check on the upgraded client must retain the prior success and show the latest attempt");

            recent.error=null;
            recent.FinishCheck(nextCheck,false);
            recent=serializer.Deserialize<Report>(serializer.Serialize(recent));
            Assert(Setup.ReportHeader(recent).EndsWith(DateTimeOffset.Parse(nextCheck,CultureInfo.InvariantCulture).ToLocalTime().ToString("g"))
                && Setup.LastCheckSummary(recent).EndsWith("No changes to upload") && Setup.LastSuccessfulSync(recent)==upload.ToLocalTime().ToString("g"),
                "An unchanged successful check advances the persisted header and retains the upload time");

            var partial=new Report();
            partial.PreserveSuccessfulCheck();
            partial.lastSuccess=lastUpload;
            partial.skills=new SkillsReport{unavailableUntil=1};
            partial.FinishCheck(failedCheck,true);
            Assert(Setup.ReportHeader(partial)=="Last sync report" && Setup.LastSuccessfulSync(partial)!=null,
                "A partial upload must not be reported as a completed check");
        }
        private static long Digest(string value) {
            long hash=0;
            foreach(byte b in Encoding.UTF8.GetBytes(value)) hash=(hash*131+b)%2147483647;
            return hash;
        }
    }
}
