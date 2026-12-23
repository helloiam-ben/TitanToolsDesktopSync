using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("TitanTools Desktop Sync")]
[assembly: AssemblyProduct("TitanTools Desktop Sync")]
[assembly: AssemblyVersion("1.3.3.0")]
[assembly: AssemblyFileVersion("1.3.3.0")]

namespace TitanToolsDesktopSync {
    internal static class Program {
        [STAThread]
        private static int Main(string[] args) {
            // Retired versions registered this argument in Task Scheduler.
            if (Array.IndexOf(args,"--background")>=0) return 0;
            bool fromWindows=Array.IndexOf(args,Startup.WindowsLaunchArgument)>=0;
            using (var instance=new Mutex(false,@"Local\"+RecipeSync.TaskName+" window")) {
                bool ownsInstance;
                try { ownsInstance=instance.WaitOne(0); }
                catch(AbandonedMutexException) { ownsInstance=true; }
                if(!ownsInstance) {
                    if(!fromWindows) Setup.ShowExistingWindow();
                    return 0;
                }
                try {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (var helmet = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
                    using (var window = new Setup()) {
                        if (helmet != null) window.Icon = helmet;
                        window.Run(fromWindows && Startup.ShouldStartMinimised());
                    }
                } finally { instance.ReleaseMutex(); }
            }
            return 0;
        }
    }

    internal sealed class Settings {
        public Settings() { includeGuildCache=true; }
        public string source {get;set;}
        public string owner {get;set;}
        public string profileId {get;set;}
        public string protectedKey {get;set;}
        public bool includeGuildCache {get;set;}
    }
    internal sealed class AppPreferences {
        public bool autoSync {get;set;}
        public bool startMinimised {get;set;}
    }
    internal sealed class Report {
        public long snapshotAt {get;set;}
        public string fingerprint {get;set;}
        public string profileId {get;set;}
        public string lastSuccess {get;set;}
        public string lastCheck {get;set;}
        public string lastSuccessfulCheck {get;set;}
        public bool checkedNoChanges {get;set;}
        public string error {get;set;}
        public SyncResult result {get;set;}
        public LootReport loot {get;set;}
        public SkillsReport skills {get;set;}

        internal bool CheckFailed {
            get { return !String.IsNullOrEmpty(error) || skills!=null && !String.IsNullOrEmpty(skills.error)
                || loot!=null && !String.IsNullOrEmpty(loot.error); }
        }
        internal bool SkillUploadsUnavailable { get { return skills!=null && skills.unavailableUntil!=0; } }

        internal DateTimeOffset? LatestUploadTime() {
            DateTimeOffset latest=DateTimeOffset.MinValue;
            foreach(string stamp in new[]{lastSuccess,skills==null?null:skills.lastSuccess,loot==null?null:loot.lastSuccess}) {
                var date=ReadTime(stamp);
                if(date.HasValue && date.Value>latest) latest=date.Value;
            }
            return latest==DateTimeOffset.MinValue ? (DateTimeOffset?)null : latest;
        }

        internal DateTimeOffset? LatestSuccessfulCheckTime() {
            if(lastSuccessfulCheck!=null) return ReadTime(lastSuccessfulCheck);
            return (!CheckFailed && !SkillUploadsUnavailable ? ReadTime(lastCheck) : null) ?? LatestUploadTime();
        }

        internal void PreserveSuccessfulCheck() {
            if(lastSuccessfulCheck!=null) return;
            var previous=LatestSuccessfulCheckTime();
            // An empty value distinguishes a migrated report with no successful check from an older report.
            lastSuccessfulCheck=previous.HasValue ? previous.Value.ToString("o",CultureInfo.InvariantCulture) : "";
        }

        internal void FinishCheck(string time,bool uploaded) {
            lastCheck=time;
            bool successful=!CheckFailed && !SkillUploadsUnavailable;
            checkedNoChanges=successful && !uploaded;
            if(successful) lastSuccessfulCheck=time;
        }

        private static DateTimeOffset? ReadTime(string value) {
            DateTimeOffset parsed;
            return DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.None,out parsed) ? parsed : (DateTimeOffset?)null;
        }
    }
    internal sealed class LootReport {
        public string fingerprint {get;set;}
        public string error {get;set;}
        public string lastSuccess {get;set;}
        public LootResult result {get;set;}
    }
    internal sealed class LootResult {
        public int added {get;set;}
        public int duplicates {get;set;}
        public int recovered {get;set;}
        public int dismissed {get;set;}
    }
    internal sealed class SkillsReport {
        public long snapshotAt {get;set;}
        public string fingerprint {get;set;}
        public string error {get;set;}
        public string lastSuccess {get;set;}
        public long unavailableUntil {get;set;}
        public SkillResult result {get;set;}
    }
    internal sealed class SkillResult {
        public int saved {get;set;}
        public int unchanged {get;set;}
        public Skip[] skipped {get;set;}
    }
    internal sealed class SkillReportRow {
        public string character {get;set;}
        public int profession {get;set;}
        public int skill {get;set;}
        public int max {get;set;}
        public long seen {get;set;}
    }
    internal sealed class SyncResult {
        public int saved {get;set;}
        public int held {get;set;}
        public int unchanged {get;set;}
        public Skip[] skipped {get;set;}
        public string error {get;set;}
    }
    internal sealed class Skip {
        public string character {get;set;}
        public int profession {get;set;}
        public string reason {get;set;}
    }

    internal static class RecipeSync {
        internal const string Website="https://forever.titan-guild.com.au/";
        internal static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TitanToolsRecipeSync");
        internal static readonly string Executable=Path.Combine(Folder,"TitanToolsDesktopSync.exe");
        internal static readonly string TaskName="TitanTools Profession Sync ("+WindowsIdentity.GetCurrent().User.Value+")";
        private static readonly string SettingsFile=Path.Combine(Folder,"settings.json"), ReportFile=Path.Combine(Folder,"last-sync.json"),
            PreferencesFile=Path.Combine(Folder,"preferences.json");
        private static readonly Regex KeyPattern=new Regex(@"\Atitan_recipe_[A-Za-z0-9_-]{43}\z",RegexOptions.CultureInvariant);
        private static JavaScriptSerializer Json() { return new JavaScriptSerializer {MaxJsonLength=1024*1024,RecursionLimit=16}; }

        internal static Settings ReadSettings() { return Read<Settings>(SettingsFile); }
        internal static Report ReadReport() { return Read<Report>(ReportFile); }
        internal static AppPreferences ReadPreferences() { return Read<AppPreferences>(PreferencesFile) ?? new AppPreferences(); }
        internal static void SetAutoSync(bool enabled) {
            var preferences=ReadPreferences();
            preferences.autoSync=enabled;
            SavePreferences(preferences);
        }
        internal static void SetStartMinimised(bool enabled) {
            var preferences=ReadPreferences();
            preferences.startMinimised=enabled;
            Startup.UpgradeCommand();
            SavePreferences(preferences);
        }
        private static void SavePreferences(AppPreferences preferences) {
            EnsureLocalPath(PreferencesFile);
            Directory.CreateDirectory(Folder);
            Save(PreferencesFile,preferences);
        }
        internal static bool ValidKey(string key) { return key!=null && KeyPattern.IsMatch(key); }
        internal static void RejectLocalReparsePoint(string path) {
            try {
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Desktop Sync cannot use a redirected local settings or installation path.");
            } catch(FileNotFoundException) { }
            catch(DirectoryNotFoundException) { }
        }
        private static void EnsureLocalPath(string path) {
            RejectLocalReparsePoint(Folder);
            RejectLocalReparsePoint(path);
        }
        private static T Read<T>(string path) where T:class {
            EnsureLocalPath(path);
            var file=new FileInfo(path);
            if (!file.Exists) return null;
            if(file.Length>1024*1024) throw new InvalidDataException("A local sync file exceeds the size limit.");
            return Json().Deserialize<T>(File.ReadAllText(path,Encoding.UTF8));
        }
        private static void Save(string path, object data) {
            EnsureLocalPath(path);
            string temp=path+"."+Guid.NewGuid().ToString("N");
            try {
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var writer=new StreamWriter(stream,new UTF8Encoding(false))) writer.Write(Json().Serialize(data));
                if(File.Exists(path)) File.Replace(temp,path,null);
                else File.Move(temp,path);
            } finally { if(File.Exists(temp)) File.Delete(temp); }
        }

        internal static string Protect(string key) {
            if(!ValidKey(key)) throw new InvalidDataException("Enter the device key from Profession Hub.");
            byte[] bytes=Encoding.Unicode.GetBytes(key);
            try { return "dpapi:"+Convert.ToBase64String(ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser)); }
            finally { Array.Clear(bytes,0,bytes.Length); }
        }
        internal static string Unprotect(string value) {
            if(String.IsNullOrEmpty(value) || value.Length>8192) throw new InvalidDataException("The stored device key is missing or invalid.");
            byte[] cipher;
            if(value.StartsWith("dpapi:",StringComparison.Ordinal)) cipher=Convert.FromBase64String(value.Substring(6));
            else if(Regex.IsMatch(value,@"\A(?:[A-Fa-f0-9]{2})+\z")) {
                cipher=new byte[value.Length/2];
                for(int index=0;index<cipher.Length;index++) cipher[index]=Convert.ToByte(value.Substring(index*2,2),16);
            } else throw new InvalidDataException("The stored device key is invalid.");
            byte[] bytes=ProtectedData.Unprotect(cipher,null,DataProtectionScope.CurrentUser);
            try { return Encoding.Unicode.GetString(bytes); }
            finally { Array.Clear(bytes,0,bytes.Length); }
        }
        private static string Fingerprint(string text) {
            using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-","").ToLowerInvariant();
        }
        internal static int Run(CancellationToken cancellation) { return WithLock(() => Upload(cancellation)); }
        private static int WithLock(Func<int> action) {
            using(var gate=new Mutex(false,@"Local\"+TaskName)) {
                bool owned;
                try { owned=gate.WaitOne(0); } catch(AbandonedMutexException) { owned=true; }
                if(!owned) return 0;
                try { return action(); }
                finally { gate.ReleaseMutex(); }
            }
        }
        private const string GuildSyncFingerprint = "guild-sync-1\n";
        private static int Upload(CancellationToken cancellation) {
            cancellation.ThrowIfCancellationRequested();
            var settings=ReadSettings();
            if(settings==null) return 0;
            var previous=ReadReport() ?? new Report();
            if(previous.profileId!=settings.profileId) previous=new Report {profileId=settings.profileId};
            string lastReport=Json().Serialize(previous);
            previous.PreserveSuccessfulCheck();
            RecipeCache cache=null;
            string sourceError=TrySync(delegate { cache=new RecipeCache(settings.source,true); });
            if(sourceError!=null) {
                previous.error=sourceError;
                previous.FinishCheck(ReportTime(),false);
                if(Json().Serialize(previous)!=lastReport) Save(ReportFile,previous);
                return 1;
            }
            string token=null;
            Func<string> key=()=>token ?? (token=Unprotect(settings.protectedKey));
            bool uploaded=false;
            try {
                previous.error=TrySync(delegate {
                    string owner=ResolveOwner(settings,cache);
                    if(owner==null) return;
                    int count;
                    string text=cache.Export(owner,out count,settings.includeGuildCache,allowEmpty:true);
                    if(text==null) return;
                    string hash=Fingerprint(GuildSyncFingerprint+text);
                    if(previous.error==null && previous.fingerprint==hash) {
                        if(previous.snapshotAt==cache.SnapshotAt) return;
                        if(previous.result!=null && previous.result.held==0 && (previous.result.skipped ?? new Skip[0]).Length==0) {
                            previous.snapshotAt=cache.SnapshotAt;
                            return;
                        }
                    }
                    cancellation.ThrowIfCancellationRequested();
                    previous.result=Send(text,cache.SnapshotAt,key(),null,cancellation);
                    previous.snapshotAt=cache.SnapshotAt;
                    previous.fingerprint=hash;
                    previous.lastSuccess=ReportTime();
                    uploaded=true;
                },cancellation);
                cancellation.ThrowIfCancellationRequested();
                var skills=previous.skills ?? (previous.skills=new SkillsReport());
                skills.error=TrySync(delegate {
                    if(skills.unavailableUntil>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return;
                    string owner=ResolveOwner(settings,cache);
                    if(owner==null) return;
                    var reports=cache.ExportSkills(owner,settings.includeGuildCache);
                    if(reports.Length==0) return;
                    string hash=Fingerprint(GuildSyncFingerprint+Json().Serialize(reports));
                    if(skills.error==null && skills.fingerprint==hash && skills.result!=null &&
                        (skills.snapshotAt==cache.SnapshotAt || (skills.result.skipped ?? new Skip[0]).Length==0)) {
                        skills.snapshotAt=cache.SnapshotAt;
                        return;
                    }
                    cancellation.ThrowIfCancellationRequested();
                    var result=SendSkills(reports,key(),null,cancellation);
                    if(result==null) {
                        skills.unavailableUntil=DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
                        return;
                    }
                    skills.unavailableUntil=0;
                    skills.result=result;
                    skills.snapshotAt=cache.SnapshotAt;
                    skills.fingerprint=hash;
                    skills.lastSuccess=ReportTime();
                    uploaded=true;
                },cancellation);
                cancellation.ThrowIfCancellationRequested();
                var loot=previous.loot ?? (previous.loot=new LootReport());
                loot.error=TrySync(delegate {
                    string text=cache.ExportLoot();
                    if(text==null) return;
                    string hash=Fingerprint(GuildSyncFingerprint+text);
                    if(loot.error==null && loot.fingerprint==hash) return;
                    cancellation.ThrowIfCancellationRequested();
                    loot.result=SendLoot(text,key(),null,cancellation);
                    loot.fingerprint=hash;
                    loot.lastSuccess=ReportTime();
                    uploaded=true;
                },cancellation);
                cancellation.ThrowIfCancellationRequested();
                previous.FinishCheck(ReportTime(),uploaded);
                return previous.CheckFailed ? 1 : 0;
            } finally {
                if(Json().Serialize(previous)!=lastReport) Save(ReportFile,previous);
            }
        }
        private static string ResolveOwner(Settings settings,RecipeCache cache) {
            if(!String.IsNullOrEmpty(settings.owner)) return settings.owner;
            var profiles=cache.Characters();
            return profiles.Length==1 ? profiles[0].Id : null;
        }
        private static string ReportTime() { return DateTimeOffset.UtcNow.ToString("o",CultureInfo.InvariantCulture); }
        private static string TrySync(Action action,CancellationToken cancellation=default(CancellationToken)) {
            try { action(); return null; }
            catch(UnauthorizedAccessException) { return "Windows could not read the selected file. Check its location and access."; }
            catch(CryptographicException) { return "Windows cannot read this device key. Pair the app again under this Windows account."; }
            catch(HttpRequestException) { return "The Tracker could not be reached. The next check will retry."; }
            catch(TaskCanceledException) { cancellation.ThrowIfCancellationRequested(); return "The Tracker took too long to reply. The next check will retry."; }
            catch(InvalidDataException error) { return error.Message; }
            catch(DecoderFallbackException) { return "The TitanTools save contains invalid text."; }
            catch(IOException error) { return error.Message; }
        }
        private const string RecipeRoute="api/profession-sync", LootRoute=RecipeRoute+"/loot-history", SkillsRoute=RecipeRoute+"/skills";
        internal static SyncResult Send(string text,long time,string key,HttpMessageHandler handler=null,CancellationToken cancellation=default(CancellationToken)) {
            using(var client=Connect(key,handler)) {
                var answer=Send<SyncResult>(client,RecipeRoute,new {text=text,snapshotAt=time},key,cancellation);
                if(answer==null || answer.skipped==null || answer.saved<0 || answer.held<0 || answer.unchanged<0)
                    throw new InvalidDataException("The Tracker returned an invalid recipe sync report.");
                return answer;
            }
        }
        internal static LootResult SendLoot(string text,string key,HttpMessageHandler handler=null,CancellationToken cancellation=default(CancellationToken)) {
            using(var client=Connect(key,handler)) {
                if(!CheckDeviceAccess(client,key,cancellation))
                    throw new InvalidDataException("The Tracker does not support automatic guild loot sync yet. Recipes and skills will still sync.");
                var answer=Send<LootResult>(client,LootRoute,new {text=text},key,cancellation);
                if(answer==null || answer.added<0 || answer.duplicates<0 || answer.recovered<0 || answer.recovered>500 || answer.dismissed<0)
                    throw new InvalidDataException("The Tracker returned an invalid loot sync report.");
                long total=(long)answer.added+answer.duplicates+answer.dismissed;
                if(total<1 || total>500)
                    throw new InvalidDataException("The Tracker returned an invalid loot sync report.");
                return answer;
            }
        }
        internal static SkillResult SendSkills(SkillReportRow[] reports,string key,HttpMessageHandler handler=null,CancellationToken cancellation=default(CancellationToken)) {
            using(var client=Connect(key,handler)) {
                bool unavailable;
                var answer=Send<SkillResult>(client,SkillsRoute,new {reports=reports},key,cancellation,out unavailable);
                if(unavailable) return null;
                if(answer==null || answer.skipped==null || answer.saved<0 || answer.unchanged<0
                    || (long)answer.saved+answer.unchanged+answer.skipped.Length!=reports.Length)
                    throw new InvalidDataException("The Tracker returned an invalid profession skill report.");
                return answer;
            }
        }
        private const string LootProtocolHeader="X-TitanTools-Loot-Review", GuildSyncHeader="X-TitanTools-Guild-Sync";
        private static bool CheckDeviceAccess(HttpClient client,string key,CancellationToken cancellation=default(CancellationToken)) {
            cancellation.ThrowIfCancellationRequested();
            using(var request=NewRequest(HttpMethod.Get,LootRoute,key))
            using(var reply=client.SendAsync(request,cancellation).GetAwaiter().GetResult()) {
                CheckStatus(reply,true);
                if(reply.StatusCode!=HttpStatusCode.NoContent)
                    throw new InvalidDataException("The Tracker could not verify this device key.");
                System.Collections.Generic.IEnumerable<string> values;
                if(!reply.Headers.TryGetValues(GuildSyncHeader,out values)) return false;
                foreach(string value in values) if(value=="1") return true;
                return false;
            }
        }
        private static string CheckAndProtectKey(string key) {
            string protectedKey=Protect(key);
            string error=TrySync(delegate { using(var client=Connect(key,null)) CheckDeviceAccess(client,key); });
            if(error!=null) throw new InvalidDataException(error);
            return protectedKey;
        }
        private static HttpClient Connect(string key,HttpMessageHandler handler) {
            if(!ValidKey(key)) throw new InvalidDataException("The device key is invalid. Pair the app again.");
            if(handler==null) {
                ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
                handler=new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false};
            }
            return new HttpClient(handler) {Timeout=TimeSpan.FromSeconds(20),MaxResponseContentBufferSize=1024*1024};
        }
        private static HttpRequestMessage NewRequest(HttpMethod method,string route,string key) {
            var request=new HttpRequestMessage(method,Website+route);
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
            if(route==LootRoute && method==HttpMethod.Post) request.Headers.Add(LootProtocolHeader,"1");
            return request;
        }
        private static T Send<T>(HttpClient client,string route,object body,string key,CancellationToken cancellation) {
            bool unavailable;
            return Send<T>(client,route,body,key,cancellation,out unavailable);
        }
        private static T Send<T>(HttpClient client,string route,object body,string key,CancellationToken cancellation,out bool unavailable) {
            unavailable=false;
            cancellation.ThrowIfCancellationRequested();
            using(var request=NewRequest(HttpMethod.Post,route,key)) {
                request.Content=new StringContent(Json().Serialize(body),Encoding.UTF8,"application/json");
                using(var reply=client.SendAsync(request,cancellation).GetAwaiter().GetResult()) {
                    if(route==SkillsRoute && SkillRouteUnavailable(reply)) {
                        unavailable=true;
                        return default(T);
                    }
                    CheckStatus(reply,route==LootRoute,route==SkillsRoute);
                    try { return Json().Deserialize<T>(reply.Content.ReadAsStringAsync().GetAwaiter().GetResult()); }
                    catch(ArgumentException) { throw new InvalidDataException("The Tracker returned an invalid sync report."); }
                    catch(InvalidOperationException) { throw new InvalidDataException("The Tracker returned an invalid sync report."); }
                }
            }
        }
        private static bool SkillRouteUnavailable(HttpResponseMessage reply) {
            if(reply.StatusCode==HttpStatusCode.NotFound || reply.StatusCode==HttpStatusCode.MethodNotAllowed) return true;
            // Existing Tracker builds return the website's sign-in response for an unrecognised API route.
            if(reply.StatusCode!=HttpStatusCode.Unauthorized || reply.Content==null) return false;
            try {
                var body=Json().Deserialize<SyncResult>(reply.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                return body!=null && body.error=="Sign in with Discord";
            } catch(ArgumentException) { return false; }
            catch(InvalidOperationException) { return false; }
        }
        private static void CheckStatus(HttpResponseMessage reply,bool loot,bool skills=false) {
            if(reply.IsSuccessStatusCode) return;
            string error;
            switch((int)reply.StatusCode) {
                case 401:error="This device key has been revoked or is no longer valid.";break;
                case 403:error="Current guild access and an approved character link are required to sync "+(loot?"loot history.":skills?"profession skills.":"recipes.");break;
                case 404:case 405:error=loot ? "The Tracker has not enabled loot history uploads yet." : "Tracker sync returned HTTP "+(int)reply.StatusCode+".";break;
                case 409:error="Wait for WoW to write a newer save, then try again.";break;
                case 426:error="Update TitanTools Desktop Sync from the guild download and try again.";break;
                case 429:case 503:error="The Tracker is busy. The next scheduled check will retry.";break;
                default:error="Tracker sync returned HTTP "+(int)reply.StatusCode+".";break;
            }
            throw new InvalidDataException(error);
        }

        internal static void Pair(string source,string owner,string key,bool includeGuildCache) {
            string protectedKey=CheckAndProtectKey(key);
            ChangeInstallation(delegate {
                EnsureLocalPath(SettingsFile);
                Directory.CreateDirectory(Folder);
                CopyApp();
                Save(SettingsFile,new Settings {
                    source=source,owner=owner,protectedKey=protectedKey,
                    profileId=Guid.NewGuid().ToString("N"),includeGuildCache=includeGuildCache
                });
            });
        }
        private static Settings RequirePairing() {
            var settings=ReadSettings();
            if(settings==null || String.IsNullOrEmpty(settings.protectedKey))
                throw new InvalidOperationException("Pair this PC first.");
            return settings;
        }
        internal static void SaveAccount(string source,string owner,bool includeGuildCache) {
            ChangeInstallation(delegate {
                var settings=RequirePairing();
                settings.source=source;
                settings.owner=owner;
                settings.includeGuildCache=includeGuildCache;
                settings.profileId=Guid.NewGuid().ToString("N");
                Save(SettingsFile,settings);
            });
        }
        internal static void ReplaceKey(string key) {
            string protectedKey=CheckAndProtectKey(key);
            ChangeInstallation(delegate {
                var settings=RequirePairing();
                settings.protectedKey=protectedKey;
                settings.profileId=Guid.NewGuid().ToString("N");
                Save(SettingsFile,settings);
            });
        }
        private static void CopyApp() {
            EnsureLocalPath(Executable);
            string running=Application.ExecutablePath;
            if(String.Equals(running,Executable,StringComparison.OrdinalIgnoreCase)) return;
            string temp=Executable+"."+Guid.NewGuid().ToString("N");
            try {
                File.Copy(running,temp);
                if(File.Exists(Executable)) File.Replace(temp,Executable,null);
                else File.Move(temp,Executable);
            } finally { if(File.Exists(temp)) File.Delete(temp); }
        }
        internal static void UpdateInstalledApp() {
            if(String.Equals(Application.ExecutablePath,Executable,StringComparison.OrdinalIgnoreCase)) return;
            ChangeInstallation(delegate {
                EnsureLocalPath(Executable);
                Directory.CreateDirectory(Folder);
                if(File.Exists(Executable) && AssemblyName.GetAssemblyName(Executable).Version>=Assembly.GetExecutingAssembly().GetName().Version) return;
                CopyApp();
            });
        }
        internal static void WipeConfig() {
            ChangeInstallation(delegate {
                EnsureLocalPath(PreferencesFile);
                EnsureLocalPath(ReportFile);
                EnsureLocalPath(SettingsFile);
                Startup.SetEnabled(false);
                LegacySchedule.Disable();
                if(!Directory.Exists(Folder)) return;
                File.Delete(PreferencesFile);
                File.Delete(ReportFile);
                File.Delete(SettingsFile);
            });
        }
        private static void ChangeInstallation(Action action) {
            bool ran=false;
            WithLock(delegate {
                action();
                ran=true;
                return 0;
            });
            if(!ran) throw new InvalidOperationException("A sync is already running. Try again in a few seconds.");
        }
    }

    internal static class Startup {
        internal const string WindowsLaunchArgument="--windows-startup";
        private const string Path=@"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Name="TitanTools Desktop Sync";
        internal static bool IsEnabled() {
            using(var run=Registry.CurrentUser.OpenSubKey(Path)) {
                string value=run==null ? null : run.GetValue(Name) as string;
                return SameCommand(value,Command()) || SameCommand(value,LegacyCommand());
            }
        }
        internal static bool ShouldStartMinimised() {
            try { return IsEnabled() && RecipeSync.ReadPreferences().startMinimised; }
            catch(Exception) { return false; } // A corrupt or unreadable preference falls back to the visible window.
        }
        internal static void UpgradeCommand() {
            using(var run=Registry.CurrentUser.OpenSubKey(Path,true)) {
                if(run!=null && SameCommand(run.GetValue(Name) as string,LegacyCommand()))
                    run.SetValue(Name,Command(),RegistryValueKind.String);
            }
        }
        internal static void SetEnabled(bool enabled) {
            if(enabled) RecipeSync.UpdateInstalledApp();
            using(var run=enabled ? Registry.CurrentUser.CreateSubKey(Path) : Registry.CurrentUser.OpenSubKey(Path,true)) {
                if(enabled) run.SetValue(Name,Command(),RegistryValueKind.String);
                else if(run!=null) run.DeleteValue(Name,false);
            }
        }
        private static bool SameCommand(string value,string command) {
            return String.Equals(value,command,StringComparison.OrdinalIgnoreCase);
        }
        private static string LegacyCommand() { return "\"" + RecipeSync.Executable + "\""; }
        private static string Command() { return LegacyCommand() + " " + WindowsLaunchArgument; }
    }

    internal static class LegacySchedule {
        internal static void Disable() {
            try {
                dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
                service.Connect();
                dynamic task=service.GetFolder("\\").GetTask(RecipeSync.TaskName);
                if(task.Enabled) task.Enabled=false;
            } catch(Exception error) {
                if(error.HResult!=unchecked((int)0x80070002) && error.HResult!=unchecked((int)0x80070003)) throw;
            }
        }
    }

}
