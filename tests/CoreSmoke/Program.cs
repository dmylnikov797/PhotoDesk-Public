using PhotoDesk.Core;
using PhotoDesk.Core.Editing;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Core.Upload;

static void Check(bool success, string scenario)
{
    if (!success) throw new InvalidOperationException(scenario);
    Console.WriteLine($"PASS {scenario}");
}

var folder = Directory.CreateTempSubdirectory("PhotoDeskCoreSmoke-");
try
{
    var store = new UploadStore(Path.Combine(folder.FullName, "queue.db"));
    var photo = Path.Combine(folder.FullName, "2024-01-02.jpg");
    File.WriteAllBytes(photo, [1, 2, 3]);
    Check(store.Enqueue(UploadEngine.ExpandPaths([folder.FullName])) == 1, "Manual folder selection");
    var item = store.Get(UploadState.Pending).Single();
    Check(!item.Confirmed && item.AlbumId is null && store.Enqueue([photo]) == 0, "One pending entry per file");
    store.SetState(item.Id, UploadState.Ready);
    store.Confirm("test-album");
    var ready = store.Get(UploadState.Ready).Single();
    Check(ready.Confirmed && ready.AlbumId == "test-album", "Explicit confirmation with album");
    store.SetState(item.Id, UploadState.Duplicate);
    store.ClearFinished();
    Check(store.Get().Count == 0, "Skip existing server asset and clear queue");
    store.Enqueue([photo]);
    store.CancelUnconfirmed();
    Check(store.Get().Count == 0, "Cancel pending upload");
}
finally
{
    folder.Delete(recursive: true);
}

var gate = new PauseGate();
gate.Pause();
var waiting = gate.WaitAsync(CancellationToken.None);
Check(!waiting.IsCompleted, "Pause");
gate.Resume();
await waiting.WaitAsync(TimeSpan.FromSeconds(2));
Check(!gate.IsPaused, "Resume");
Check(TypedDate.TryParse("2024-02-29", "13:45", out var date, out _) &&
    date == new DateTime(2024, 2, 29, 13, 45, 0), "Manual date and time");
var faces = FaceCrop.VisibleFaces([new FaceBox(null, 10, 10, 50, 50, 100, 100)], EditState.None);
Check(faces.Count == 1 && faces[0].X2 == .5, "Face crop coordinates");
var pixels = new PixelImage(Enumerable.Repeat((byte)100, 32 * 32 * 4).ToArray(), 32, 32, 96);
var result = PhotoEnhancer.Apply(pixels, new Enhancement { Exposure = .25 });
Check(result.Bgra[0] != 100 && pixels.Bgra[0] == 100, "Non-destructive enhancement");

Check(ImmichClient.NormalizeApiUrl("photos.example") == "https://photos.example/api", "HTTPS by default");
Check(ImmichClient.ValidAddresses("http://server.local:2283", "https://photos.example"), "Explicit LAN server");
Check(!ImmichClient.ValidAddresses("", "http://photos.example"), "No public plaintext endpoint");
Check(!ImmichClient.ValidAddresses("https://user@photos.example", ""), "Reject URL credentials");
Check(!ImmichClient.ValidAddresses("https://photos.example/?key=value", ""), "Reject URL parameters");
Check(!ImmichClient.ValidAddresses("file:///example", ""), "Reject non-HTTP schemes");
Check(!new ImmichCredentials("sample-value", null).ToString().Contains("sample-value"), "Redact credentials");
 
foreach (var code in new[] { "en", "ru" })
{
    PhotoDesk.Core.Lang.Set(code);
    bool ru = code == "ru";
    Check(PhotoDesk.Core.Lang.T("Добро пожаловать в PhotoDesk") ==
        (ru ? "Добро пожаловать в PhotoDesk" : "Welcome to PhotoDesk"), code + " welcome");
    Check(PhotoDesk.Core.Lang.F("Выбрано {0}", 7) ==
        (ru ? "Выбрано 7" : "Selected: 7"), code + " interpolation");
    Check(PhotoDesk.Core.Lang.Culture.DateTimeFormat.GetMonthName(1) ==
        (ru ? "январь" : "January"), code + " month");
}
