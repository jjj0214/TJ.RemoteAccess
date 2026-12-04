// SPDX-License-Identifier: GPL-2.0-or-later
using System.Net;
using System.Text.Json;
using TJ.RemoteAccess.Lab;
using Xunit;

public sealed class LabRecentServersTests
{
    private static LabRecentServer Entry(string pin, string alias = "", int second = 0) =>
        new(pin, alias, DateTimeOffset.UnixEpoch.AddSeconds(second), "ID / LAN / direct TLS",
            Directory: "https://directory.example.test/", Stun: "stun:directory.example.test:3478",
            Interactive: true);
    [Fact] public void ReconnectPreservesFullIdentityAliasAndMostRecentOrder()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new LabRecentServerStore(dir.FullName);
            string a = new('A',64), b = new('B',64);
            store.RecordSuccessful(Entry(a,second:1) with { LanHint = "192.168.10.20" });
            store.Rename(a,"Inspection PC");
            store.RecordSuccessful(Entry(b,second:2));
            store.RecordSuccessful(Entry(a,second:3) with { Route = "ID / External P2P / direct TLS" });
            var loaded = new LabRecentServerStore(dir.FullName).Load();
            Assert.Equal(2,loaded.Count);
            Assert.Equal(a,loaded[0].Pin);
            Assert.Equal("Inspection PC",loaded[0].DisplayName);
            Assert.Equal(a[..32],loaded[0].ServerId);
            Assert.True(loaded[0].Interactive);
            Assert.Equal("192.168.10.20",loaded[0].LanHint);
            Assert.Equal("https://directory.example.test/",loaded[0].Directory);
            Assert.Equal("ID / External P2P / direct TLS",loaded[0].Route);
            store.Remove(a);
            Assert.Single(store.Load());
            Assert.Equal(b,store.Load()[0].Pin);
        }
        finally { dir.Delete(true); }
    }
    [Fact] public void CatalogDoesNotStoreCredentialsOrReplaceIdRouteWithDirectAddress()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var store=new LabRecentServerStore(dir.FullName);
            string pin=new('A',64);
            store.RecordSuccessful(Entry(pin));
            store.RecordSuccessful(new LabRecentServer(pin,"Direct profile",DateTimeOffset.UtcNow,
                "IP / direct TLS",Guid.NewGuid().ToString("N")));
            var entry=Assert.Single(store.Load());
            Assert.True(entry.IsId);
            Assert.Equal("",entry.ProfileId);
            Assert.Equal("IP / direct TLS",entry.Route);
            using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName,"viewer-recent.json")));
            var row=doc.RootElement[0];
            Assert.False(row.TryGetProperty("ClientCertificateThumbprint",out _));
            Assert.False(row.TryGetProperty("PasswordValue",out _));
            Assert.False(row.TryGetProperty("Host",out _));
            Assert.Equal(JsonValueKind.False,row.GetProperty("Password").ValueKind);
        }
        finally { dir.Delete(true); }
    }
    [Fact] public void InvalidEntryCannotOverwriteHistory()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var store=new LabRecentServerStore(dir.FullName);
            string pin=new('C',64);
            store.RecordSuccessful(Entry(pin));
            Assert.Throws<InvalidDataException>(()=>store.Rename(pin,"bad\nname"));
            Assert.Throws<InvalidDataException>(()=>store.RecordSuccessful(Entry("bad")));
            Assert.Throws<InvalidDataException>(()=>store.RecordSuccessful(Entry(pin) with { Directory="https://user:pass@directory.example.test/" }));
            Assert.Throws<InvalidDataException>(()=>store.RecordSuccessful(Entry(pin) with { Interactive=false,Password=false }));
            Assert.Equal(pin,Assert.Single(store.Load()).Pin);
        }
        finally { dir.Delete(true); }
    }
    [Fact] public void CorruptCatalogFailsClosedWithoutReplacing()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var store=new LabRecentServerStore(dir.FullName);
            string path=Path.Combine(dir.FullName,"viewer-recent.json");
            File.WriteAllText(path,"[null]");
            Assert.Throws<InvalidDataException>(()=>store.RecordSuccessful(Entry(new string('A',64))));
            Assert.Equal("[null]",File.ReadAllText(path));
        }
        finally { dir.Delete(true); }
    }
    [Fact] public void SameTruncatedIdDoesNotMergeDifferentFullPins()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var store=new LabRecentServerStore(dir.FullName);
            string a=new string('A',32)+new string('B',32), b=new string('A',32)+new string('C',32);
            store.RecordSuccessful(Entry(a));store.RecordSuccessful(Entry(b));
            Assert.Equal(2,store.Load().Count);
        }
        finally { dir.Delete(true); }
    }
    [Fact] public void FavoritesSurviveReconnectAndSearchUsesFullIdOrAlias()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var store=new LabRecentServerStore(dir.FullName);
            string a=new('A',64), b=new('B',64);
            store.RecordSuccessful(Entry(a,second:1));
            store.Rename(a,"Inspection PC");
            store.SetFavorite(a,true);
            store.RecordSuccessful(Entry(b,second:4));
            store.RecordSuccessful(Entry(a,second:2));
            var all=new LabRecentServerStore(dir.FullName).Load();
            Assert.True(all.Single(e=>e.Pin==a).Favorite);
            Assert.Equal(a,LabRecentServerStore.Filter(all,"").First().Pin);
            Assert.Equal(a,Assert.Single(LabRecentServerStore.Filter(all,"inspection")).Pin);
            Assert.Equal(b,Assert.Single(LabRecentServerStore.Filter(all,LabIdDirectory.DisplayId(b[..32]))).Pin);
            Assert.Empty(LabRecentServerStore.Filter(all,"does-not-exist"));
            store.SetFavorite(a,false);
            Assert.Equal(b,LabRecentServerStore.Filter(store.Load(),"").First().Pin);
        }
        finally { dir.Delete(true); }
    }
    [Fact] public void CapacityPreservesFavoritesBeforeEvictingOldRecentServers()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var store=new LabRecentServerStore(dir.FullName);
            string pin=new('A',64);
            store.RecordSuccessful(Entry(pin));
            store.SetFavorite(pin,true);
            for (int i=1;i<=LabRecentServerStore.Capacity;i++)
                store.RecordSuccessful(Entry(i.ToString("X64"),second:i));
            Assert.Equal(LabRecentServerStore.Capacity,store.Load().Count);
            Assert.Contains(store.Load(), e=>e.Pin==pin && e.Favorite);
        }
        finally { dir.Delete(true); }
    }
    [Fact] public void IngressSelectionRejectsAmbiguousOverlappingInterfaces()
    {
        var a=new LabLanDiscovery.Subnet(IPAddress.Parse("192.168.1.20"),IPAddress.Parse("255.255.255.0"),2);
        var b=new LabLanDiscovery.Subnet(IPAddress.Parse("192.168.1.30"),IPAddress.Parse("255.255.255.0"),3);
        var peer=IPAddress.Parse("192.168.1.40");
        Assert.Equal(b,LabLanDiscovery.SelectReplySubnet([a,b],peer,b.Broadcast,3));
        Assert.Equal(b,LabLanDiscovery.SelectReplySubnet([a,b],peer,b.Local,3));
        Assert.Null(LabLanDiscovery.SelectReplySubnet([a,b],peer,b.Broadcast,0));
        Assert.Null(LabLanDiscovery.SelectReplySubnet([a,b],peer,b.Local,2));
        Assert.Equal(b,LabLanDiscovery.SelectReplySubnet([a,b],b.Local,b.Local,1));
        Assert.Null(LabLanDiscovery.SelectReplySubnet([a,b],IPAddress.Parse("10.0.0.1"),b.Broadcast,3));
    }
    [Fact] public void EditingRouteRetainsIdentityAndSuccessfulConnectionMetadata()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var store=new LabRecentServerStore(dir.FullName);
            var entry=Entry(new string('A',64),"Inspection",second:9) with { Favorite=true };
            store.RecordSuccessful(entry);
            store.EditConnection(entry.Pin,true,false,"192.168.193.115");
            var saved=Assert.Single(store.Load());
            Assert.Equal(entry.Pin,saved.Pin);
            Assert.Equal(entry.Directory,saved.Directory);
            Assert.Equal(entry.LastConnectedUtc,saved.LastConnectedUtc);
            Assert.Equal(entry.Route,saved.Route);
            Assert.Equal(entry.Alias,saved.Alias);
            Assert.True(saved.Favorite);
            Assert.True(saved.TryLan);
            Assert.False(saved.P2p);
            Assert.Equal("192.168.193.115",saved.LanHint);
            Assert.Throws<InvalidDataException>(()=>store.EditConnection(entry.Pin,false,false,""));
            Assert.Throws<InvalidDataException>(()=>store.EditConnection(entry.Pin,true,false,"192.168.193.0/24"));
            Assert.Equal(saved,Assert.Single(store.Load()));
            store.EditConnection(entry.Pin,false,true,"192.168.193.115");
            Assert.Equal("",Assert.Single(store.Load()).LanHint);
        }
        finally { dir.Delete(true); }
    }
    [Fact] public async Task PresenceValidatesFullPinAndExpiresAtSignedLeaseDeadline()
    {
        using var rsa=System.Security.Cryptography.RSA.Create(2048);
        var req=new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=Presence fixture",rsa,
            System.Security.Cryptography.HashAlgorithmName.SHA256,System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension(
            new System.Security.Cryptography.OidCollection{new System.Security.Cryptography.Oid(LabCertificates.ServerEku)},true));
        var now=DateTimeOffset.UtcNow;
        using var cert=req.CreateSelfSigned(now.AddDays(-1),now.AddDays(1));
        var lease=LabIdDirectory.CreateLease(cert,"192.168.193.115",15544,0,now);
        string pin=LabCertificates.Hash(cert);
        var entry=Entry(pin);
        var handler=new PresenceHandler(HttpStatusCode.OK,JsonSerializer.Serialize(lease));
        var result=await LabRecentPresence.CheckAsync(entry,CancellationToken.None,
            origin=>new LabIdDirectoryClient(origin,handler));
        Assert.Equal(LabPresenceKind.Registered,result.Kind);
        Assert.Equal(LabPresenceKind.Unknown,result.At(DateTimeOffset.FromUnixTimeSeconds(lease.IssuedUnix+LabIdDirectory.LeaseSeconds)));
        Assert.Equal("https://directory.example.test/v1/leases/"+entry.ServerId,handler.RequestUri);
        Assert.Equal(1,handler.RequestCount);
        string wrong=pin[..32]+new string(pin[32]=='A'?'B':'A',32);
        var bad=await LabRecentPresence.CheckAsync(Entry(wrong),CancellationToken.None,
            origin=>new LabIdDirectoryClient(origin,new PresenceHandler(HttpStatusCode.OK,JsonSerializer.Serialize(lease))));
        Assert.Equal(LabPresenceKind.IdentityInvalid,bad.Kind);
    }

    [Theory]
    [InlineData(404,"", "NotRegistered")]
    [InlineData(503,"", "Unknown")]
    [InlineData(429,"", "Unknown")]
    [InlineData(200,"{invalid", "Unknown")]
    public async Task PresenceDoesNotTreatDirectoryFailureAsOffline(int status,string body,string expected)
    {
        var handler=new PresenceHandler((HttpStatusCode)status,body);
        var result=await LabRecentPresence.CheckAsync(Entry(new string('A',64)),CancellationToken.None,
            origin=>new LabIdDirectoryClient(origin,handler));
        Assert.Equal(expected,result.Kind.ToString());
        Assert.Equal(1,handler.RequestCount);
    }

    [Fact] public async Task DirectOnlyHistoryNeverCallsDirectory()
    {
        var direct=new LabRecentServer(new string('A',64),"Direct",DateTimeOffset.UtcNow,"IP / direct TLS",
            Guid.NewGuid().ToString("N"));
        var result=await LabRecentPresence.CheckAsync(direct,CancellationToken.None,
            _=>throw new InvalidOperationException("Must not contact a server or Directory."));
        Assert.Equal(LabPresenceKind.DirectOnly,result.Kind);
    }

    private sealed class PresenceHandler(HttpStatusCode status,string body):HttpMessageHandler
    {
        public string? RequestUri {get;private set;}
        public int RequestCount {get;private set;}
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get,request.Method);
            Assert.Null(request.Content);
            Assert.Null(request.Headers.Authorization);
            RequestUri=request.RequestUri!.AbsoluteUri;RequestCount++;
            return Task.FromResult(new HttpResponseMessage(status){
                Content=new StringContent(body,System.Text.Encoding.UTF8,"application/json")});
        }
    }
    [Fact] public void ExplicitLanHintNeverScansOrTargetsOtherSubnet()
    {
        var a=new LabLanDiscovery.Subnet(IPAddress.Parse("192.168.1.20"),IPAddress.Parse("255.255.255.0"),2);
        var targets=LabLanDiscovery.TargetsFor(a,null);
        Assert.Equal(2,targets.Length);
        Assert.Contains(targets,t=>t.Address.Equals(a.Broadcast));
        var hint=LabLanDiscovery.ParseHint("192.168.1.40");
        Assert.Equal(hint,Assert.Single(LabLanDiscovery.TargetsFor(a,hint)).Address);
        Assert.Empty(LabLanDiscovery.TargetsFor(a,IPAddress.Parse("192.168.2.40")));
        Assert.Throws<InvalidDataException>(()=>LabLanDiscovery.ParseHint("not-an-ip"));
        Assert.Throws<InvalidDataException>(()=>LabLanDiscovery.ParseHint("127.0.0.1"));
    }
}
