using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using JacRed.Infrastructure.Persistence;
using JacRed.Infrastructure.Utils;
using JacRed.Models.Details;

namespace JacRed.Application.Dev
{
    public class DevMaintenanceService : IDevMaintenanceService
    {

        public object UpdateSize()
        {

            #region getSizeInfo
            long getSizeInfo(string sizeName)
            {
                if (string.IsNullOrWhiteSpace(sizeName))
                    return 0;

                try
                {
                    double size = 0.1;
                    var gsize = Regex.Match(sizeName, "([0-9\\.,]+) (Mb|МБ|GB|ГБ|TB|ТБ)", RegexOptions.IgnoreCase).Groups;
                    if (!string.IsNullOrWhiteSpace(gsize[2].Value))
                    {
                        if (double.TryParse(gsize[1].Value.Replace(",", "."), NumberStyles.Any, CultureInfo.InvariantCulture, out size) && size != 0)
                        {
                            if (gsize[2].Value.ToLower() is "gb" or "гб")
                                size *= 1024;

                            if (gsize[2].Value.ToLower() is "tb" or "тб")
                                size *= 1048576;

                            return (long)(size * 1048576);
                        }
                    }
                }
                catch { }

                return 0;
            }
            #endregion

            foreach (var item in FileDB.masterDb.OrderBy(i => i.Value.fileTime).ToArray())
            {
                using (var fdb = FileDB.OpenWrite(item.Key))
                {
                    var keysToRemove = new List<string>();
                    foreach (var torrent in fdb.Database)
                    {
                        if (torrent.Value == null)
                        {
                            keysToRemove.Add(torrent.Key);
                            continue;
                        }
                        torrent.Value.size = getSizeInfo(torrent.Value.sizeName);
                        torrent.Value.updateTime = DateTime.UtcNow;
                        FileDB.SetShard(item.Key, torrent.Value.updateTime);
                    }
                    foreach (var k in keysToRemove)
                        fdb.Database.Remove(k);

                    fdb.savechanges = true;
                }
            }

            FileDB.SaveChangesToFile();
            return new { ok = true };
        }

        public object ResetCheckTime()
        {

            foreach (var item in FileDB.masterDb.ToArray())
            {
                using (var fdb = FileDB.OpenWrite(item.Key))
                {
                    var keysToRemove = new List<string>();
                    foreach (var torrent in fdb.Database)
                    {
                        if (torrent.Value == null)
                        {
                            keysToRemove.Add(torrent.Key);
                            continue;
                        }
                        torrent.Value.checkTime = DateTime.Today.AddDays(-1);
                    }
                    foreach (var k in keysToRemove)
                        fdb.Database.Remove(k);

                    fdb.savechanges = true;
                }
            }

            FileDB.SaveChangesToFile();
            return new { ok = true };
        }

        public object UpdateDetails()
        {

            foreach (var item in FileDB.masterDb.ToArray())
            {
                using (var fdb = FileDB.OpenWrite(item.Key))
                {
                    var keysToRemove = new List<string>();
                    foreach (var torrent in fdb.Database)
                    {
                        if (torrent.Value == null)
                        {
                            keysToRemove.Add(torrent.Key);
                            continue;
                        }
                        FileDB.updateFullDetails(torrent.Value);

                        torrent.Value.updateTime = DateTime.UtcNow;
                        FileDB.SetShard(item.Key, torrent.Value.updateTime);
                    }
                    foreach (var k in keysToRemove)
                        fdb.Database.Remove(k);

                    fdb.savechanges = true;
                }
            }

            FileDB.SaveChangesToFile();
            return new { ok = true };
        }

        static int updateSearchNameRunning;

        /// <summary>
        /// Recomputes _sn/_so and moves a torrent whose bucket key changed (a fixed name, a new SearchName rule).
        /// Only a bucket that changed is written: a pass over the whole fdb otherwise rewrites every file.
        /// </summary>
        public object UpdateSearchName()
        {
            // A client that times out and calls again would start a second pass over the same buckets.
            if (Interlocked.Exchange(ref updateSearchNameRunning, 1) == 1)
                return new { ok = false, error = "already running" };

            try
            {
                return UpdateSearchNameCore();
            }
            finally
            {
                Volatile.Write(ref updateSearchNameRunning, 0);
            }
        }

        object UpdateSearchNameCore()
        {
            int changedBuckets = 0, migrated = 0, removedBuckets = 0;

            foreach (var item in FileDB.masterDb.ToArray())
            {
                using (var fdb = FileDB.OpenWrite(item.Key))
                {
                    bool changed = false;
                    var keysToRemove = new List<string>();
                    var toMigrate = new List<(string url, TorrentDetails t, string newKey)>();
                    foreach (var torrent in fdb.Database)
                    {
                        if (torrent.Value == null)
                        {
                            keysToRemove.Add(torrent.Key);
                            continue;
                        }

                        if (string.IsNullOrWhiteSpace(torrent.Value.name))
                        {
                            torrent.Value.name = torrent.Value.title ?? "";
                            changed = true;
                        }

                        if (string.IsNullOrWhiteSpace(torrent.Value.originalname))
                        {
                            torrent.Value.originalname = torrent.Value.title ?? torrent.Value.name ?? "";
                            changed = true;
                        }

                        // Same fallbacks as a new torrent in FileDB.AddOrUpdate: SearchName may be null (CJK, punctuation),
                        // then _sn takes the title and _so the name (not empty here)
                        string sn = StringConvert.SearchName(torrent.Value.name) ?? StringConvert.SearchName(torrent.Value.title);
                        string so = StringConvert.SearchName(torrent.Value.originalname) ?? StringConvert.SearchName(torrent.Value.name);
                        if (sn != torrent.Value._sn || so != torrent.Value._so)
                        {
                            torrent.Value._sn = sn;
                            torrent.Value._so = so;
                            changed = true;
                        }

                        // Если ключ бакета изменился (например починили name) — переносим торрент в правильный бакет, чтобы поиск находил по новому ключу
                        string newKey = FileDB.KeyForTorrent(torrent.Value.name, torrent.Value.originalname);
                        if (!string.IsNullOrEmpty(newKey) && newKey != item.Key && newKey.IndexOf(':') > 0)
                            toMigrate.Add((torrent.Key, torrent.Value, newKey));
                    }
                    foreach (var k in keysToRemove)
                        fdb.Database.Remove(k);
                    foreach (var (url, t, newKey) in toMigrate)
                    {
                        fdb.Database.Remove(url);
                        FileDB.MigrateTorrentToNewKey(t, newKey);
                        migrated++;
                    }
                    if (fdb.Database.Count == 0)
                    {
                        FileDB.RemoveKeyFromMasterDb(item.Key);
                        removedBuckets++;
                    }
                    if (changed || keysToRemove.Count > 0 || toMigrate.Count > 0)
                    {
                        fdb.savechanges = true;
                        changedBuckets++;
                    }
                }
            }

            FileDB.SaveChangesToFile();
            return new { ok = true, changedBuckets, migrated, removedBuckets };
        }

    }
}
