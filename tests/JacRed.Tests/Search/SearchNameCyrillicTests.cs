using System.Diagnostics;
using System.Text;
using JacRed.Application.Dev;
using JacRed.Application.Index;
using JacRed.Application.Search;
using JacRed.Infrastructure.Indexers;
using JacRed.Infrastructure.Persistence;
using JacRed.Infrastructure.Utils;
using JacRed.Models.Details;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace JacRed.Tests.Search;

/// <summary>
/// SearchName dropped Cyrillic letters outside the Russian alphabet: the Kazakh series "Сәке" was
/// searched as "ске" and found "Подслушано в Рыбинске", not the "Саке" release. They are now written
/// with the Russian letters, on the query side and the release side alike.
/// </summary>
[Collection("FastDb index")]
public class SearchNameCyrillicTests : IDisposable
{
    const string UrlBase = "https://example.test/search-name-cyrillic/";

    // Digits only: a Latin tag would turn a Russian query into "Русское English".
    readonly string _tag = (Math.Abs(Guid.NewGuid().GetHashCode()) % 90_000_000 + 10_000_000).ToString();
    readonly List<string> _keys = new();

    public void Dispose()
    {
        foreach (string key in _keys)
        {
            try
            {
                using (var fdb = FileDB.OpenWrite(key))
                {
                    fdb.Database.Clear();
                    fdb.savechanges = true;
                }
            }
            catch
            {
                // ignore cleanup races
            }

            FileDB.RemoveKeyFromMasterDb(key);
            try
            {
                string path = FileDB.PathForKey(key);
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // ignore
            }
        }
    }

    [Theory]
    [InlineData("Сәке", "саке")]
    [InlineData("СӘКЕ", "саке")]
    [InlineData("Қазақ елі", "казакели")]
    [InlineData("Ғұмыр", "гумыр")]
    [InlineData("Өмір", "омир")]
    [InlineData("Үңгір", "унгир")]
    [InlineData("Һ", "х")]
    [InlineData("Їжак і Єва", "ижакиева")]
    [InlineData("Ґудзик", "гудзик")]
    [InlineData("Ўладзімір", "уладзимир")]
    [InlineData("Љубав и Ђорђе", "льубавиджордже")]
    public void SearchName_WritesNonRussianCyrillicWithRussianLetters(string value, string expected)
    {
        Assert.Equal(expected, StringConvert.SearchName(value));
    }

    [Theory]
    [InlineData("Ёжик в тумане", "ежиквтумане")]
    [InlineData("Щит и меч", "шитимеч")]
    [InlineData("The Office (US)", "theofficeus")]
    [InlineData("鬼滅の刃", null)]
    public void SearchName_KeepsOtherLettersAsBefore(string value, string expected)
    {
        Assert.Equal(expected, StringConvert.SearchName(value));
    }

    [Fact]
    public void SearchName_ComposedLetterGivesTheSameAsBaseLetterWithMark()
    {
        // "ѝ" and "и" + U+0300 are one name; й and ё are Russian letters of their own (pre-existing).
        for (char c = '\u0400'; c <= '\u052F'; c++)
        {
            string decomposed = c.ToString().Normalize(NormalizationForm.FormD);
            if (decomposed.Length == 1 || "йЙёЁ".Contains(c))
                continue;
            Assert.True(StringConvert.SearchName("x" + decomposed) == StringConvert.SearchName("x" + c),
                $"U+{(int)c:X4} {c}: {StringConvert.SearchName("x" + c)} vs {StringConvert.SearchName("x" + decomposed)}");
        }
    }

    [Fact]
    public void SearchName_LongInputIsLinear()
    {
        var sb = new StringBuilder();
        while (sb.Length < 1_000_000)
            sb.Append("Сәке ӘҚ ске ");
        string value = sb.ToString();

        var sw = Stopwatch.StartNew();
        string sn = StringConvert.SearchName(value);
        sw.Stop();

        Assert.StartsWith("сакеакске", sn);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"SearchName took {sw.ElapsedMilliseconds} ms on 1 MB");
    }

    [Fact]
    public async Task TextSearch_KazakhQuery_FindsRussianSpellingNotWordsEndingTheSameWay()
    {
        Seed("sake", $"Саке {_tag}", $"Sake {_tag}", "serial");
        Seed("rybinsk", $"Подслушано в Рыбинске {_tag}", $"Podslushano v Rybinske {_tag}", "serial");
        FastDbIndex.Default.RebuildIfChanged();

        Assert.Equal(new[] { "sake" }, await TextSearch($"Сәке {_tag}"));
    }

    [Fact]
    public async Task TextSearch_RussianQuery_FindsReleaseNamedInKazakh()
    {
        Seed("kazakh-name", $"Сәке {_tag}", $"Sake {_tag}", "serial");
        FastDbIndex.Default.RebuildIfChanged();

        Assert.Equal(new[] { "kazakh-name" }, await TextSearch($"Саке {_tag}"));
    }

    [Fact]
    public void UpdateSearchName_MovesTorrentFromOldRuleBucket()
    {
        string name = $"Сәке {_tag}", original = $"Sake {_tag}";
        string oldKey = $"ске{_tag}:sake{_tag}";
        string newKey = FileDB.KeyForTorrent(name, original);
        Assert.Equal($"саке{_tag}:sake{_tag}", newKey);
        _keys.Add(oldKey);
        _keys.Add(newKey);

        // A torrent stored by the old SearchName: its bucket and _sn lack the Kazakh letter.
        var t = Torrent("old-rule", name, original, "serial");
        t._sn = "ске" + _tag;
        t._so = "sake" + _tag;
        using (var fdb = FileDB.OpenWrite(oldKey))
        {
            fdb.Database[t.url] = t;
            fdb.savechanges = true;
        }
        FileDB.SetShard(oldKey, t.updateTime);

        new DevMaintenanceService().UpdateSearchName();

        Assert.False(FileDB.masterDb.ContainsKey(oldKey));
        Assert.True(FileDB.masterDb.ContainsKey(newKey));
        var moved = FileDB.OpenRead(newKey, cache: false)[t.url];
        Assert.Equal("саке" + _tag, moved._sn);
        Assert.Equal(t.magnet, moved.magnet);
    }

    [Fact]
    public void UpdateSearchName_LeavesUnchangedBucketFileAsItWas()
    {
        Seed("russian", $"Саке {_tag}", $"Sake {_tag}", "serial");
        string path = FileDB.PathForKey(FileDB.KeyForTorrent($"Саке {_tag}", $"Sake {_tag}"));
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, old);

        new DevMaintenanceService().UpdateSearchName();

        Assert.Equal(old, File.GetLastWriteTimeUtc(path));
    }

    async Task<string[]> TextSearch(string query)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var results = await IndexerSearchEngine.SearchCombinedAsync(
            new IndexerSearchRequest { Query = query },
            cache,
            new JackettSearchService(FastDbIndex.Default));

        return results.Where(r => r.Details != null && r.Details.StartsWith(UrlBase) && r.Details.EndsWith("/" + _tag))
            .Select(r => r.Details.Substring(UrlBase.Length, r.Details.Length - UrlBase.Length - _tag.Length - 1))
            .Distinct()
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
    }

    void Seed(string id, string name, string original, string type)
    {
        string key = FileDB.KeyForTorrent(name, original);
        if (!_keys.Contains(key))
            _keys.Add(key);

        using var fdb = FileDB.OpenWrite(key);
        fdb.AddOrUpdate(Torrent(id, name, original, type));
    }

    TorrentDetails Torrent(string id, string name, string original, string type) => new()
    {
        url = UrlBase + id + "/" + _tag,
        trackerName = PickTracker(),
        types = new[] { type },
        title = $"{name} / {original} (2023) WEB-DL 1080p",
        name = name,
        originalname = original,
        magnet = "magnet:?xt=urn:btih:" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(id + _tag))),
        sid = 10,
        pir = 1,
        sizeName = "1 GB",
        relased = 2023,
        createTime = DateTime.UtcNow,
        updateTime = DateTime.UtcNow
    };

    static string PickTracker()
    {
        var sync = AppInit.conf.synctrackers;
        if (sync != null && sync.Length > 0)
            return sync[0];
        return "kinozal";
    }
}
