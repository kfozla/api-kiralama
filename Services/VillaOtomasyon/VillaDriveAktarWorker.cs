using api_kiralama.Services.YapayZeka;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading.Channels;
using api_kiralama.Data;
using api_kiralama.Dtos;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Services.VillaOtomasyon;

public record VillaDriveIsDurumu(
    Guid Id, int EmlakId, string Durum, int Toplam, int Eklenen,
    int Atlanan, int Basarisiz, List<string> Hatalar, DateTime OlusturulmaUtc);

public record VillaDriveIs(Guid Id, int EmlakId, string Url, List<string> DosyaIds);

public class VillaDriveKuyruk
{
    private readonly Channel<VillaDriveIs> _queue = Channel.CreateBounded<VillaDriveIs>(10);
    private readonly ConcurrentDictionary<Guid, VillaDriveIsDurumu> _jobs = new();
    private readonly object _gate = new();
    public ChannelReader<VillaDriveIs> Reader => _queue.Reader;

    public VillaDriveIsDurumu Add(int villaId, VillaDriveAktarRequest request)
    {
        lock (_gate)
        {
            foreach (var row in _jobs.Values.Where(x =>
                         x.Durum is not ("Bekliyor" or "Isleniyor") &&
                         x.OlusturulmaUtc < DateTime.UtcNow.AddHours(-24)))
                _jobs.TryRemove(row.Id, out _);

            if (_jobs.Count >= 500)
                throw new InvalidOperationException("Aktarım geçmişi kapasitesi dolu; daha sonra deneyin.");
            if (_jobs.Values.Any(x => x.EmlakId == villaId && x.Durum is ("Bekliyor" or "Isleniyor")))
                throw new InvalidOperationException("Bu villa için zaten bir fotoğraf aktarımı devam ediyor.");

            var ids = request.DosyaIds.Distinct().ToList();
            var job = new VillaDriveIs(Guid.NewGuid(), villaId, request.DriveUrl, ids);
            var state = new VillaDriveIsDurumu(job.Id, villaId, "Bekliyor", ids.Count,
                0, 0, 0, new(), DateTime.UtcNow);
            _jobs[job.Id] = state;

            if (!_queue.Writer.TryWrite(job))
            {
                _jobs.TryRemove(job.Id, out _);
                throw new InvalidOperationException("Fotoğraf aktarım kuyruğu dolu. Daha sonra deneyin.");
            }

            return state;
        }
    }

    public VillaDriveIsDurumu? Get(Guid id) => _jobs.TryGetValue(id, out var job) ? job : null;
    public void Update(VillaDriveIsDurumu status) => _jobs[status.Id] = status;
}

public class VillaDriveAktarWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly VillaDriveKuyruk _queue;
    private readonly ILogger<VillaDriveAktarWorker> _logger;

    public VillaDriveAktarWorker(IServiceScopeFactory scopes, VillaDriveKuyruk queue,
        ILogger<VillaDriveAktarWorker> logger)
    {
        _scopes = scopes;
        _queue = queue;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(ct))
        {
            var state = _queue.Get(job.Id)! with { Durum = "Isleniyor" };
            _queue.Update(state);

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMinutes(15));
                var token = timeout.Token;

                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<AiPanel>().Yukle(token);
                var drive = scope.ServiceProvider.GetRequiredService<VillaDriveService>();
                var manifest = await drive.ListAsync(job.Url, token);
                var selected = manifest.Where(x => job.DosyaIds.Contains(x.File.Id)).ToList();
                if (selected.Count != job.DosyaIds.Count)
                    throw new InvalidOperationException("Bazı seçilen dosyalar artık klasörde yok.");
                if (selected.Sum(x => x.File.Boyut) > 500L * 1024 * 1024)
                    throw new ArgumentException("Tek aktarım en fazla 500 MB olabilir.");

                foreach (var item in selected)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var bytes = await drive.DownloadAsync(job.Url, item, token);
                        var hash = Convert.ToHexString(SHA256.HashData(bytes));
                        using var photoScope = _scopes.CreateScope();
                        var photos = photoScope.ServiceProvider.GetRequiredService<EmlakFotografS3Service>();
                        using var stream = new MemoryStream(bytes);
                        IFormFile file = new FormFile(stream, 0, bytes.LongLength, "file", item.File.Ad)
                        {
                            Headers = new HeaderDictionary(),
                            ContentType = item.File.MimeType
                        };
                        var result = await photos.UploadAsync(job.EmlakId, new List<IFormFile> { file }, hash);
                        state = result.Count == 0 ? state with { Atlanan = state.Atlanan + 1 }
                            : state with { Eklenen = state.Eklenen + result.Count };
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        _logger.LogWarning("Drive fotoğraf aktarımında hata. Villa {VillaId}, tür {ErrorType}",
                            job.EmlakId, ex.GetType().Name);
                        state = state with
                        {
                            Basarisiz = state.Basarisiz + 1,
                            Hatalar = state.Hatalar.Append(item.File.Ad + ": fotoğraf aktarılamadı.").ToList()
                        };
                    }
                    _queue.Update(state);
                }

                if (state.Eklenen + state.Atlanan > 0)
                {
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var villa = await db.Emlaklar.FirstOrDefaultAsync(x => x.Id == job.EmlakId && !x.IsDeleted, token);
                    if (villa != null)
                    {
                        villa.OtomasyonDriveKlasorId = VillaDriveService.Folder(job.Url).Id;
                        await db.SaveChangesAsync(token);
                    }
                }

                state = state with
                {
                    Durum = state.Basarisiz == 0 ? "Tamamlandi" :
                        state.Eklenen + state.Atlanan > 0 ? "KismiBasarili" : "Basarisiz"
                };
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Drive aktarım işi tamamlanamadı. Villa {VillaId}, tür {ErrorType}",
                    job.EmlakId, ex.GetType().Name);
                state = state with
                {
                    Durum = state.Eklenen + state.Atlanan > 0 ? "KismiBasarili" : "Basarisiz",
                    Basarisiz = state.Toplam - state.Eklenen - state.Atlanan,
                    Hatalar = state.Hatalar.Append("Aktarım tamamlanamadı. Kalan dosyaları yeniden deneyin.").ToList()
                };
            }
            _queue.Update(state);
        }
    }
}