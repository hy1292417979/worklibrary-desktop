using Microsoft.Data.Sqlite;

namespace WorkLibrary.Core;

/// <summary>Management records are independent of the file index and survive rescans.</summary>
public sealed class WorkspaceStore : IDisposable
{
    private readonly object _gate = new();
    private SqliteConnection _connection;
    private SqliteTransaction? _transaction;
    private readonly Dictionary<string, FileEntry[]> _searchSnapshots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EntryMetadata[]> _metadataSearchSnapshots = new(StringComparer.Ordinal);
    public string DatabasePath { get; }

    public WorkspaceStore(string dbPath)
    {
        DatabasePath = Path.GetFullPath(dbPath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connection = Open(DatabasePath);
        Initialize();
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        command.ExecuteNonQuery();
        return connection;
    }

    private void Initialize()
    {
        lock (_gate)
        {
            if (Scalar<long>("PRAGMA user_version;") > 2) throw new InvalidDataException("管理数据库来自更新的软件版本，请先更新软件。");
            Execute("""
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;
                CREATE TABLE IF NOT EXISTS libraries(id TEXT PRIMARY KEY, name TEXT NOT NULL, root_path TEXT NOT NULL COLLATE NOCASE UNIQUE, technical_path TEXT NOT NULL DEFAULT '');
                CREATE TABLE IF NOT EXISTS entries(library_id TEXT NOT NULL, relative_path TEXT NOT NULL COLLATE NOCASE, parent_path TEXT NOT NULL COLLATE NOCASE, name TEXT NOT NULL, is_directory INTEGER NOT NULL, length INTEGER NOT NULL, modified_utc INTEGER NOT NULL, missing INTEGER NOT NULL DEFAULT 0, identity TEXT, seen_scan TEXT NOT NULL DEFAULT '', PRIMARY KEY(library_id,relative_path), FOREIGN KEY(library_id) REFERENCES libraries(id) ON DELETE CASCADE);
                CREATE INDEX IF NOT EXISTS entries_parent ON entries(library_id,parent_path,missing,is_directory DESC,name COLLATE NOCASE);
                CREATE INDEX IF NOT EXISTS entries_identity ON entries(library_id,identity);
                CREATE TABLE IF NOT EXISTS metadata(library_id TEXT NOT NULL, relative_path TEXT NOT NULL COLLATE NOCASE, tags TEXT NOT NULL DEFAULT '', notes TEXT NOT NULL DEFAULT '', favorite INTEGER NOT NULL DEFAULT 0, PRIMARY KEY(library_id,relative_path), FOREIGN KEY(library_id) REFERENCES libraries(id) ON DELETE CASCADE);
                CREATE TABLE IF NOT EXISTS projects(id TEXT PRIMARY KEY, library_id TEXT NOT NULL, relative_path TEXT NOT NULL COLLATE NOCASE, display_name TEXT NOT NULL, year INTEGER, month INTEGER, types TEXT NOT NULL DEFAULT '', status TEXT NOT NULL DEFAULT '未设置', customer TEXT NOT NULL DEFAULT '', region TEXT NOT NULL DEFAULT '', tags TEXT NOT NULL DEFAULT '', notes TEXT NOT NULL DEFAULT '', missing INTEGER NOT NULL DEFAULT 0, UNIQUE(library_id,relative_path), FOREIGN KEY(library_id) REFERENCES libraries(id) ON DELETE CASCADE);
                CREATE TABLE IF NOT EXISTS categories(id TEXT PRIMARY KEY, project_id TEXT NOT NULL, name TEXT NOT NULL, FOREIGN KEY(project_id) REFERENCES projects(id) ON DELETE CASCADE);
                CREATE TABLE IF NOT EXISTS links(id TEXT PRIMARY KEY, category_id TEXT NOT NULL, relative_path TEXT NOT NULL COLLATE NOCASE, UNIQUE(category_id,relative_path), FOREIGN KEY(category_id) REFERENCES categories(id) ON DELETE CASCADE);
                CREATE TABLE IF NOT EXISTS logs(id TEXT PRIMARY KEY, time_utc INTEGER NOT NULL, library_id TEXT NOT NULL, kind TEXT NOT NULL, source TEXT NOT NULL, destination TEXT NOT NULL, status TEXT NOT NULL, detail TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS logs_library ON logs(library_id,time_utc DESC);
                """);
            var projectColumns = Query("PRAGMA table_info(projects);", r => r.GetString(1));
            if (!projectColumns.Contains("is_file"))
            {
                if (Scalar<long>("SELECT COUNT(*) FROM projects") > 0)
                    Backup(DatabasePath + $".before-v2-{DateTime.Now:yyyyMMdd-HHmmss}.sqlite");
                Execute("ALTER TABLE projects ADD COLUMN is_file INTEGER NOT NULL DEFAULT 0;");
                Execute("UPDATE projects SET is_file=EXISTS(SELECT 1 FROM entries e WHERE e.library_id=projects.library_id AND e.relative_path=projects.relative_path AND e.is_directory=0);");
            }
            Execute("PRAGMA user_version=2;");
        }
    }

    private SqliteCommand Command(string sql, params (string Key, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = _transaction;
        foreach (var (key, value) in parameters) command.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return command;
    }
    private int Execute(string sql, params (string Key, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        return command.ExecuteNonQuery();
    }
    private T Scalar<T>(string sql, params (string Key, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? default! : (T)Convert.ChangeType(value, typeof(T));
    }
    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string Key, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var result = new List<T>();
        while (reader.Read()) result.Add(read(reader));
        return result;
    }
    private void InTransaction(Action action)
    {
        using var transaction = _connection.BeginTransaction();
        _transaction = transaction;
        try { action(); transaction.Commit(); }
        finally { _transaction = null; }
    }
    private string Normalize(string library, string relative)
    {
        var root = Scalar<string>("SELECT root_path FROM libraries WHERE id=$id", ("$id", library));
        if (string.IsNullOrEmpty(root)) throw new ArgumentException("资料库不存在。");
        var canonical = PathRules.Relative(root, PathRules.Resolve(root, relative));
        return canonical == "." ? "" : canonical;
    }
    private static FileEntry Entry(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetInt64(4), new DateTime(r.GetInt64(5), DateTimeKind.Utc), r.GetBoolean(6), r.IsDBNull(7) ? null : r.GetString(7));
    private const string EntryColumns = "e.library_id,e.relative_path,e.name,e.is_directory,e.length,e.modified_utc,e.missing,e.identity";
    private static ProjectInfo Project(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetInt32(4), r.IsDBNull(5) ? null : r.GetInt32(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11), r.GetBoolean(12), r.GetBoolean(13));
    private const string ProjectColumns = "id,library_id,relative_path,display_name,year,month,types,status,customer,region,tags,notes,missing,is_file";
    private static string Like(string value) => value.Replace("|", "||").Replace("%", "|%").Replace("_", "|_");

    public List<LibraryInfo> ListLibraries()
    {
        lock (_gate) return Query("SELECT id,name,root_path,technical_path FROM libraries ORDER BY name", r => new LibraryInfo(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
    }
    public LibraryInfo AddLibrary(string root, string? name = null)
    {
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        if (root.EndsWith(':')) root += Path.DirectorySeparatorChar;
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("请先选择已存在的工作资料文件夹。");
        var library = new LibraryInfo(Guid.NewGuid().ToString("N"), string.IsNullOrWhiteSpace(name) ? new DirectoryInfo(root).Name : name.Trim(), root);
        lock (_gate)
        {
            if (Scalar<long>("SELECT COUNT(*) FROM libraries WHERE root_path=$root", ("$root", root)) != 0) throw new ArgumentException("这个文件夹已经添加为资料库。");
            Execute("INSERT INTO libraries(id,name,root_path) VALUES($id,$name,$root)", ("$id", library.Id), ("$name", library.Name), ("$root", library.RootPath));
        }
        return library;
    }
    public void UpdateLibrary(LibraryInfo library)
    {
        var root = Path.GetFullPath(library.RootPath);
        PathRules.Resolve(root, library.TechnicalRelativePath);
        lock (_gate) Execute("UPDATE libraries SET name=$name,root_path=$root,technical_path=$technical WHERE id=$id", ("$id", library.Id), ("$name", library.Name), ("$root", root.TrimEnd('\\').EndsWith(':') ? root : root.TrimEnd('\\')), ("$technical", PathRules.NormalizeRelative(library.TechnicalRelativePath)));
    }
    public List<FileEntry> ListEntries(string libraryId, string parentRelative, int offset = 0, int limit = 300)
    {
        lock (_gate) return Query($"SELECT {EntryColumns} FROM entries e WHERE library_id=$lib AND parent_path=$parent AND missing=0 ORDER BY is_directory DESC,name COLLATE NOCASE LIMIT $limit OFFSET $offset", Entry, ("$lib", libraryId), ("$parent", Normalize(libraryId, parentRelative)), ("$limit", Math.Clamp(limit, 1, 10000)), ("$offset", Math.Max(0, offset)));
    }
    public List<FileEntry> SearchEntries(string libraryId, string query, int offset = 0, int limit = 300)
    {
        return SearchSnapshot(GetSearchSnapshot(libraryId), query, offset, limit, CancellationToken.None, GetMetadataMatches(libraryId, query, CancellationToken.None));
    }
    internal HashSet<string> GetMetadataMatches(string libraryId, string query, CancellationToken token)
    {
        var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (query.Length == 0) return matches;
        var snapshot = GetMetadataSearchSnapshot(libraryId, token);
        for (var i = 0; i < snapshot.Length; i++)
        {
            if (i % 512 == 0) token.ThrowIfCancellationRequested();
            var entry = snapshot[i];
            if (entry.Tags.Contains(query, StringComparison.OrdinalIgnoreCase) || entry.Notes.Contains(query, StringComparison.OrdinalIgnoreCase)) matches.Add(entry.RelativePath);
        }
        token.ThrowIfCancellationRequested();
        return matches;
    }
    internal EntryMetadata[] GetMetadataSearchSnapshot(string libraryId, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (!_metadataSearchSnapshots.TryGetValue(libraryId, out var snapshot))
            {
                using var command = Command("SELECT library_id,relative_path,tags,notes,favorite FROM metadata WHERE library_id=$lib AND (tags<>'' OR notes<>'')", ("$lib", libraryId));
                using var reader = command.ExecuteReader();
                var entries = new List<EntryMetadata>();
                while (reader.Read())
                {
                    if (entries.Count % 512 == 0) token.ThrowIfCancellationRequested();
                    entries.Add(new EntryMetadata(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4)));
                }
                token.ThrowIfCancellationRequested();
                snapshot = entries.ToArray();
                _metadataSearchSnapshots[libraryId] = snapshot;
            }
            return snapshot;
        }
    }
    internal FileEntry[] GetSearchSnapshot(string libraryId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_searchSnapshots.TryGetValue(libraryId, out var snapshot))
            {
                using var command = Command($"SELECT {EntryColumns} FROM entries e WHERE library_id=$lib AND missing=0 ORDER BY is_directory DESC,name COLLATE NOCASE,relative_path COLLATE NOCASE", ("$lib", libraryId));
                using var reader = command.ExecuteReader();
                var items = new List<FileEntry>();
                while (reader.Read())
                {
                    if (items.Count % 512 == 0) cancellationToken.ThrowIfCancellationRequested();
                    items.Add(Entry(reader));
                }
                cancellationToken.ThrowIfCancellationRequested();
                snapshot = items.ToArray();
                _searchSnapshots[libraryId] = snapshot;
            }
            return snapshot;
        }
    }
    internal static List<FileEntry> SearchSnapshot(FileEntry[] snapshot, string query, int offset, int limit, CancellationToken token, ISet<string>? metadataPaths = null, string scope = "")
    {
        offset = Math.Max(0, offset); limit = Math.Clamp(limit, 1, 10000);
        var result = new List<FileEntry>(Math.Min(limit, 300));
        var matched = 0;
        for (var i = 0; i < snapshot.Length; i++)
        {
            if (i % 512 == 0) token.ThrowIfCancellationRequested();
            var entry = snapshot[i];
            if (scope.Length > 0 && (!PathRules.IsUnder(entry.RelativePath, scope) || entry.RelativePath.Equals(scope, StringComparison.OrdinalIgnoreCase))) continue;
            if (!entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) && !entry.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase) && !(metadataPaths?.Contains(entry.RelativePath) ?? false)) continue;
            if (matched++ < offset) continue;
            result.Add(entry);
            if (result.Count == limit) break;
        }
        token.ThrowIfCancellationRequested();
        return result;
    }
    public List<FileEntry> ListFavorites(string libraryId)
    {
        LibraryInfo library;
        List<FileEntry> favorites;
        lock (_gate)
        {
            library = Query("SELECT id,name,root_path,technical_path FROM libraries WHERE id=$id", r => new LibraryInfo(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)), ("$id", libraryId)).FirstOrDefault() ?? throw new ArgumentException("资料库不存在。");
            favorites = Query("SELECT m.relative_path,e.name,e.is_directory,e.length,e.modified_utc,e.missing,e.identity FROM metadata m LEFT JOIN entries e ON e.library_id=m.library_id AND e.relative_path=m.relative_path WHERE m.library_id=$lib AND m.favorite=1 ORDER BY COALESCE(e.name,m.relative_path) COLLATE NOCASE", r =>
                new FileEntry(libraryId, r.GetString(0), r.IsDBNull(1) ? r.GetString(0) == "" ? library.Name : Path.GetFileName(r.GetString(0)) : r.GetString(1), !r.IsDBNull(2) && r.GetBoolean(2), r.IsDBNull(3) ? 0 : r.GetInt64(3), r.IsDBNull(4) ? DateTime.MinValue : new DateTime(r.GetInt64(4), DateTimeKind.Utc), r.IsDBNull(5) || r.GetBoolean(5), r.IsDBNull(6) ? null : r.GetString(6)), ("$lib", libraryId));
        }
        // Favorites are management records, including entries not yet scanned or temporarily offline.
        // Only the selected favorite paths are inspected; loading this view never scans the library.
        return favorites.Select(entry => ReadLiveEntry(library.RootPath, entry)).OrderByDescending(entry => entry.IsDirectory).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
    private static FileEntry ReadLiveEntry(string root, FileEntry entry)
    {
        try
        {
            var full = PathRules.Resolve(root, entry.RelativePath);
            var attributes = File.GetAttributes(full);
            var directory = (attributes & FileAttributes.Directory) != 0;
            FileSystemInfo info = directory ? new DirectoryInfo(full) : new FileInfo(full);
            return entry with { IsDirectory = directory, Length = directory ? 0 : ((FileInfo)info).Length, ModifiedUtc = FileTimestamps.ReadModifiedUtc(info), Missing = false };
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return entry with { Missing = true }; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return entry; }
    }
    public EntryMetadata GetMetadata(string libraryId, string rel)
    {
        lock (_gate)
        {
            rel = Normalize(libraryId, rel);
            return Query("SELECT library_id,relative_path,tags,notes,favorite FROM metadata WHERE library_id=$lib AND relative_path=$rel", r => new EntryMetadata(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4)), ("$lib", libraryId), ("$rel", rel)).FirstOrDefault() ?? new EntryMetadata(libraryId, rel);
        }
    }
    public void SaveMetadata(EntryMetadata metadata)
    {
        lock (_gate)
        {
            var relative = Normalize(metadata.LibraryId, metadata.RelativePath);
            Execute("INSERT INTO metadata(library_id,relative_path,tags,notes,favorite) VALUES($lib,$rel,$tags,$notes,$favorite) ON CONFLICT(library_id,relative_path) DO UPDATE SET tags=excluded.tags,notes=excluded.notes,favorite=excluded.favorite", ("$lib", metadata.LibraryId), ("$rel", relative), ("$tags", metadata.Tags), ("$notes", metadata.Notes), ("$favorite", metadata.Favorite));
            _metadataSearchSnapshots.Remove(metadata.LibraryId);
            // Keep enough identity information to follow a newly tagged/favorited item before its first scan.
            if (relative.Length == 0) return;
            try
            {
                var root = Scalar<string>("SELECT root_path FROM libraries WHERE id=$id", ("$id", metadata.LibraryId));
                var full = PathRules.Resolve(root, relative);
                var entry = ReadLiveEntry(root, new FileEntry(metadata.LibraryId, relative, Path.GetFileName(relative), false, 0, DateTime.MinValue, true));
                if (entry.Missing) return;
                entry = entry with { Identity = (File.GetAttributes(full) & FileAttributes.ReparsePoint) == 0 ? FileIdentity.Read(full) : null };
                var seen = Scalar<string>("SELECT seen_scan FROM entries WHERE library_id=$lib AND relative_path=$rel", ("$lib", metadata.LibraryId), ("$rel", relative)) ?? "";
                UpsertEntry(entry, seen);
                _searchSnapshots.Remove(metadata.LibraryId);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // A racing filesystem change cannot invalidate an already saved management record.
            }
        }
    }
    public List<ProjectInfo> GetProjects(string libraryId)
    {
        lock (_gate) return Query($"SELECT {ProjectColumns} FROM projects WHERE library_id=$lib ORDER BY year DESC,month DESC,display_name COLLATE NOCASE", Project, ("$lib", libraryId));
    }
    public void SaveProject(ProjectInfo project)
    {
        lock (_gate)
        {
            var rel = Normalize(project.LibraryId, project.RelativePath);
            if (string.IsNullOrWhiteSpace(project.Id) || string.IsNullOrWhiteSpace(project.DisplayName)) throw new ArgumentException("请填写项目名称。");
            if (string.IsNullOrEmpty(rel)) throw new ArgumentException("请选择项目文件或文件夹，而不是整个资料库。");
            var root = Scalar<string>("SELECT root_path FROM libraries WHERE id=$id", ("$id", project.LibraryId));
            var full = PathRules.Resolve(root, rel);
            var isFile = File.Exists(full) || (!Directory.Exists(full) && project.IsFile);
            if (project.Month is < 1 or > 12) throw new ArgumentException("月份应在 1 到 12 之间。");
            InTransaction(() =>
            {
                var isNew = Scalar<long>("SELECT COUNT(*) FROM projects WHERE id=$id", ("$id", project.Id)) == 0;
                Execute("INSERT INTO projects(id,library_id,relative_path,display_name,year,month,types,status,customer,region,tags,notes,missing,is_file) VALUES($id,$lib,$rel,$name,$year,$month,$types,$status,$customer,$region,$tags,$notes,$missing,$file) ON CONFLICT(id) DO UPDATE SET relative_path=excluded.relative_path,display_name=excluded.display_name,year=excluded.year,month=excluded.month,types=excluded.types,status=excluded.status,customer=excluded.customer,region=excluded.region,tags=excluded.tags,notes=excluded.notes,missing=excluded.missing,is_file=excluded.is_file", ("$id", project.Id), ("$lib", project.LibraryId), ("$rel", rel), ("$name", project.DisplayName), ("$year", project.Year), ("$month", project.Month), ("$types", project.Types), ("$status", project.Status), ("$customer", project.Customer), ("$region", project.Region), ("$tags", project.Tags), ("$notes", project.Notes), ("$missing", project.Missing), ("$file", isFile));
                if (isNew) foreach (var name in new[] { "甲方资料", "原始数据", "过程资料", "成果资料" }) AddCategory(project.Id, name);
            });
        }
    }
    public void RemoveProject(string id) { lock (_gate) Execute("DELETE FROM projects WHERE id=$id", ("$id", id)); }
    /// <summary>Removes only project records and their category links, scoped to one library.</summary>
    public int RemoveProjects(string libraryId, IReadOnlyList<string> projectIds)
    {
        ArgumentNullException.ThrowIfNull(projectIds);
        if (string.IsNullOrWhiteSpace(libraryId)) throw new ArgumentException("请先选择资料库。", nameof(libraryId));
        if (projectIds.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("项目列表包含无效项目，请重新选择。", nameof(projectIds));
        var ids = projectIds.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return 0;
        lock (_gate)
        {
            InTransaction(() =>
            {
                if (Scalar<long>("SELECT COUNT(*) FROM libraries WHERE id=$lib", ("$lib", libraryId)) != 1)
                    throw new ArgumentException("资料库不存在，请重新选择。");
                // Validate the complete captured selection before deleting any record.
                foreach (var id in ids)
                    if (Scalar<long>("SELECT COUNT(*) FROM projects WHERE id=$id AND library_id=$lib", ("$id", id), ("$lib", libraryId)) != 1)
                        throw new ArgumentException("项目列表已变化或不属于当前资料库，请刷新后重新选择。");
                foreach (var id in ids)
                    Execute("DELETE FROM projects WHERE id=$id AND library_id=$lib", ("$id", id), ("$lib", libraryId));
            });
            return ids.Length;
        }
    }
    public List<CategoryInfo> GetCategories(string projectId) { lock (_gate) return Query("SELECT id,project_id,name FROM categories WHERE project_id=$id ORDER BY rowid", r => new CategoryInfo(r.GetString(0), r.GetString(1), r.GetString(2)), ("$id", projectId)); }
    public CategoryInfo AddCategory(string projectId, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请填写资料分类名称。");
        var category = new CategoryInfo(Guid.NewGuid().ToString("N"), projectId, name.Trim());
        lock (_gate) Execute("INSERT INTO categories(id,project_id,name) VALUES($id,$project,$name)", ("$id", category.Id), ("$project", category.ProjectId), ("$name", category.Name));
        return category;
    }
    public void RenameCategory(string id, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请填写资料分类名称。");
        lock (_gate) Execute("UPDATE categories SET name=$name WHERE id=$id", ("$id", id), ("$name", name.Trim()));
    }
    public void RemoveCategory(string id) { lock (_gate) Execute("DELETE FROM categories WHERE id=$id", ("$id", id)); }
    public List<CategoryLink> GetLinks(string categoryId) { lock (_gate) return Query("SELECT id,category_id,relative_path FROM links WHERE category_id=$id ORDER BY relative_path COLLATE NOCASE", r => new CategoryLink(r.GetString(0), r.GetString(1), r.GetString(2)), ("$id", categoryId)); }
    public void AddLink(string categoryId, string relative)
    {
        lock (_gate)
        {
            var project = Query($"SELECT {ProjectColumns} FROM projects WHERE id=(SELECT project_id FROM categories WHERE id=$id)", Project, ("$id", categoryId)).FirstOrDefault() ?? throw new ArgumentException("资料分类不存在。");
            relative = Normalize(project.LibraryId, relative);
            if (!project.IsFile && !PathRules.IsUnder(relative, project.RelativePath)) throw new ArgumentException("请选择当前项目里的文件或文件夹。");
            Execute("INSERT OR IGNORE INTO links(id,category_id,relative_path) VALUES($id,$category,$rel)", ("$id", Guid.NewGuid().ToString("N")), ("$category", categoryId), ("$rel", relative));
        }
    }
    public void RemoveLink(string id) { lock (_gate) Execute("DELETE FROM links WHERE id=$id", ("$id", id)); }

    public void ApplyPathChange(string libId, string source, string destination)
    {
        lock (_gate)
        {
            source = Normalize(libId, source);
            destination = Normalize(libId, destination);
            if (source == "" || destination == "") throw new ArgumentException("不能移动或重命名资料库根目录。");
            if (!source.Equals(destination, StringComparison.OrdinalIgnoreCase) && PathRules.IsUnder(destination, source)) throw new ArgumentException("文件夹不能移入自身的子目录。");
            if (source.Equals(destination, StringComparison.Ordinal)) return;
            InTransaction(() => ApplyPathChangeCore(libId, source, destination));
            _searchSnapshots.Remove(libId);
            _metadataSearchSnapshots.Remove(libId);
        }
    }
    private void ApplyPathChangeCore(string libId, string source, string destination)
    {
        var parameters = new[] { ("$lib", (object?)libId), ("$src", source), ("$prefix", Like(source) + Path.DirectorySeparatorChar + "%") };
        string Remap(string rel) => destination + rel[source.Length..];
        var entries = Query($"SELECT {EntryColumns},e.seen_scan FROM entries e WHERE library_id=$lib AND (relative_path=$src OR relative_path LIKE $prefix ESCAPE '|') ORDER BY length(relative_path)", r => (Entry(r), Seen: r.GetString(8)), parameters);
        var metadata = Query("SELECT relative_path,tags,notes,favorite FROM metadata WHERE library_id=$lib AND (relative_path=$src OR relative_path LIKE $prefix ESCAPE '|')", r => new EntryMetadata(libId, r.GetString(0), r.GetString(1), r.GetString(2), r.GetBoolean(3)), parameters);
        var projects = Query($"SELECT {ProjectColumns} FROM projects WHERE library_id=$lib AND (relative_path=$src OR relative_path LIKE $prefix ESCAPE '|')", Project, parameters);
        var links = Query("SELECT l.id,l.category_id,l.relative_path FROM links l JOIN categories c ON c.id=l.category_id JOIN projects p ON p.id=c.project_id WHERE p.library_id=$lib AND (l.relative_path=$src OR l.relative_path LIKE $prefix ESCAPE '|')", r => new CategoryLink(r.GetString(0), r.GetString(1), r.GetString(2)), parameters);
        Execute("DELETE FROM entries WHERE library_id=$lib AND (relative_path=$src OR relative_path LIKE $prefix ESCAPE '|')", parameters);
        Execute("DELETE FROM metadata WHERE library_id=$lib AND (relative_path=$src OR relative_path LIKE $prefix ESCAPE '|')", parameters);
        foreach (var pair in entries)
        {
            var target = Remap(pair.Item1.RelativePath);
            // Scans may already have a fresh destination row; keep its filesystem attributes.
            if (Scalar<long>("SELECT COUNT(*) FROM entries WHERE library_id=$lib AND relative_path=$rel", ("$lib", libId), ("$rel", target)) == 0)
                UpsertEntry(pair.Item1 with { RelativePath = target, Name = Path.GetFileName(target), Missing = false }, pair.Seen);
        }
        foreach (var m in metadata)
        {
            var target = Remap(m.RelativePath);
            var existing = GetMetadata(libId, target);
            SaveMetadata(m with { RelativePath = target, Tags = Merge(existing.Tags, m.Tags), Notes = Merge(existing.Notes, m.Notes), Favorite = existing.Favorite || m.Favorite });
        }
        foreach (var p in projects) Execute("UPDATE projects SET relative_path=$rel,missing=0 WHERE id=$id", ("$rel", Remap(p.RelativePath)), ("$id", p.Id));
        var technical = Scalar<string>("SELECT technical_path FROM libraries WHERE id=$id", ("$id", libId));
        if (!string.IsNullOrEmpty(technical) && PathRules.IsUnder(technical, source))
            Execute("UPDATE libraries SET technical_path=$technical WHERE id=$id", ("$id", libId), ("$technical", Remap(technical)));
        foreach (var link in links)
        {
            var target = Remap(link.RelativePath);
            Execute("DELETE FROM links WHERE category_id=$category AND relative_path=$rel AND id<>$id", ("$category", link.CategoryId), ("$rel", target), ("$id", link.Id));
            Execute("UPDATE links SET relative_path=$rel WHERE id=$id", ("$rel", target), ("$id", link.Id));
        }
    }
    private static string Merge(string first, string second) => string.IsNullOrWhiteSpace(first) || first == second ? second : string.IsNullOrWhiteSpace(second) ? first : first + Environment.NewLine + second;
    public void MarkPathMissing(string lib, string rel)
    {
        lock (_gate)
        {
            rel = Normalize(lib, rel);
            var parameters = new[] { ("$lib", (object?)lib), ("$rel", rel), ("$prefix", Like(rel) + Path.DirectorySeparatorChar + "%") };
            Execute("UPDATE entries SET missing=1 WHERE library_id=$lib AND (relative_path=$rel OR relative_path LIKE $prefix ESCAPE '|')", parameters);
            Execute("UPDATE projects SET missing=1 WHERE library_id=$lib AND (relative_path=$rel OR relative_path LIKE $prefix ESCAPE '|')", parameters);
            _searchSnapshots.Remove(lib);
        }
    }
    public bool ReconcileExternalRename(string libId, string oldRel, string newRel)
    {
        lock (_gate)
        {
            oldRel = Normalize(libId, oldRel);
            newRel = Normalize(libId, newRel);
            if (oldRel == "" || newRel == "") return false;
            var root = Scalar<string>("SELECT root_path FROM libraries WHERE id=$id", ("$id", libId));
            if (!Directory.Exists(root)) return false;
            var source = PathRules.Resolve(root, oldRel);
            var target = PathRules.Resolve(root, newRel);
            if (!IndexService.KnownAbsent(source) || (!File.Exists(target) && !Directory.Exists(target))) return false;
            var old = Query($"SELECT {EntryColumns} FROM entries e WHERE library_id=$lib AND relative_path=$rel", Entry, ("$lib", libId), ("$rel", oldRel)).FirstOrDefault();
            var identity = FileIdentity.Read(target);
            var destinationManaged = Scalar<long>("SELECT COUNT(*) FROM projects WHERE library_id=$lib AND (relative_path=$rel OR relative_path LIKE $prefix ESCAPE '|')", ("$lib", libId), ("$rel", newRel), ("$prefix", Like(newRel) + Path.DirectorySeparatorChar + "%")) != 0
                || Scalar<long>("SELECT COUNT(*) FROM metadata WHERE library_id=$lib AND (relative_path=$rel OR relative_path LIKE $prefix ESCAPE '|')", ("$lib", libId), ("$rel", newRel), ("$prefix", Like(newRel) + Path.DirectorySeparatorChar + "%")) != 0;
            if (old?.Identity != null && old.Identity == identity && !destinationManaged)
            {
                InTransaction(() => ApplyPathChangeCore(libId, oldRel, newRel));
                _searchSnapshots.Remove(libId);
                _metadataSearchSnapshots.Remove(libId);
                return true;
            }
            MarkPathMissing(libId, oldRel);
            return false;
        }
    }
    public void AddLog(OperationLog log)
    {
        lock (_gate) Execute("INSERT INTO logs(id,time_utc,library_id,kind,source,destination,status,detail) VALUES($id,$time,$lib,$kind,$source,$destination,$status,$detail)", ("$id", log.Id), ("$time", log.TimeUtc.ToUniversalTime().Ticks), ("$lib", log.LibraryId), ("$kind", log.Kind), ("$source", log.Source), ("$destination", log.Destination), ("$status", log.Status), ("$detail", log.Detail));
    }
    public List<OperationLog> GetLogs(string libraryId, int limit = 500)
    {
        lock (_gate) return Query("SELECT id,time_utc,library_id,kind,source,destination,status,detail FROM logs WHERE library_id=$lib ORDER BY time_utc DESC LIMIT $limit", r => new OperationLog(r.GetString(0), new DateTime(r.GetInt64(1), DateTimeKind.Utc), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7)), ("$lib", libraryId), ("$limit", Math.Clamp(limit, 1, 10000)));
    }

    internal void UpsertBatch(IEnumerable<FileEntry> entries, string run)
    {
        lock (_gate)
        {
            InTransaction(() => { foreach (var entry in entries) { UpsertEntry(entry, run); _searchSnapshots.Remove(entry.LibraryId); } });
        }
    }
    internal bool IsCurrentRoot(LibraryInfo library)
    {
        lock (_gate)
        {
            var root = Scalar<string>("SELECT root_path FROM libraries WHERE id=$id", ("$id", library.Id));
            return !string.IsNullOrEmpty(root) && Path.GetFullPath(root).TrimEnd('\\').Equals(Path.GetFullPath(library.RootPath).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
    }
    private void UpsertEntry(FileEntry e, string run)
    {
        Execute("INSERT INTO entries(library_id,relative_path,parent_path,name,is_directory,length,modified_utc,missing,identity,seen_scan) VALUES($lib,$rel,$parent,$name,$directory,$length,$modified,$missing,$identity,$run) ON CONFLICT(library_id,relative_path) DO UPDATE SET parent_path=excluded.parent_path,name=excluded.name,is_directory=excluded.is_directory,length=excluded.length,modified_utc=excluded.modified_utc,missing=excluded.missing,identity=excluded.identity,seen_scan=excluded.seen_scan", ("$lib", e.LibraryId), ("$rel", e.RelativePath), ("$parent", PathRules.NormalizeRelative(Path.GetDirectoryName(e.RelativePath) ?? "")), ("$name", e.Name), ("$directory", e.IsDirectory), ("$length", e.Length), ("$modified", e.ModifiedUtc.ToUniversalTime().Ticks), ("$missing", e.Missing), ("$identity", e.Identity), ("$run", run));
    }
    internal void CompleteScan(LibraryInfo library, string run, IReadOnlyCollection<string> protectedPaths)
    {
        lock (_gate)
        {
            var registeredRoot = Scalar<string>("SELECT root_path FROM libraries WHERE id=$id", ("$id", library.Id));
            if (string.IsNullOrEmpty(registeredRoot) || !Path.GetFullPath(registeredRoot).TrimEnd('\\').Equals(Path.GetFullPath(library.RootPath).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new IOException("资料库设置已改变，请在新位置重新扫描。已有管理信息已保留。");
            InTransaction(() =>
            {
            var unseen = Query($"SELECT {EntryColumns} FROM entries e WHERE library_id=$lib AND seen_scan<>$run ORDER BY length(relative_path)", Entry, ("$lib", library.Id), ("$run", run));
            var unseenGroups = unseen.Where(e => e.Identity != null).GroupBy(e => e.Identity!).ToDictionary(g => g.Key, g => g.ToList());
            var renames = new List<(string Source, string Destination)>();
            foreach (var old in unseen)
            {
                var currentRelative = old.RelativePath;
                foreach (var rename in renames)
                    if (PathRules.IsUnder(currentRelative, rename.Source)) currentRelative = rename.Destination + currentRelative[rename.Source.Length..];
                if (protectedPaths.Any(p => p == "" || PathRules.IsUnder(old.RelativePath, p) || PathRules.IsUnder(currentRelative, p)) || old.Identity == null || unseenGroups[old.Identity].Count != 1) continue;
                // A parent rename may already have placed this entry at its current live path.
                if (Scalar<long>("SELECT COUNT(*) FROM entries WHERE library_id=$lib AND relative_path=$rel AND identity=$identity AND seen_scan=$run", ("$lib", library.Id), ("$rel", currentRelative), ("$identity", old.Identity), ("$run", run)) != 0) continue;
                // Hard links and occupied/managed destinations are ambiguous: preserve the old records.
                var matches = Query($"SELECT {EntryColumns} FROM entries e WHERE library_id=$lib AND identity=$identity AND seen_scan=$run AND missing=0", Entry, ("$lib", library.Id), ("$identity", old.Identity), ("$run", run));
                if (matches.Count != 1 || matches[0].IsDirectory != old.IsDirectory) continue;
                var target = matches[0].RelativePath;
                if (protectedPaths.Any(p => p == "" || PathRules.IsUnder(target, p))) continue;
                if (Scalar<long>("SELECT COUNT(*) FROM metadata WHERE library_id=$lib AND (relative_path=$rel OR relative_path LIKE $prefix ESCAPE '|')", ("$lib", library.Id), ("$rel", target), ("$prefix", Like(target) + Path.DirectorySeparatorChar + "%")) != 0) continue;
                if (Scalar<long>("SELECT COUNT(*) FROM projects WHERE library_id=$lib AND (relative_path=$rel OR relative_path LIKE $prefix ESCAPE '|')", ("$lib", library.Id), ("$rel", target), ("$prefix", Like(target) + Path.DirectorySeparatorChar + "%")) != 0) continue;
                ApplyPathChangeCore(library.Id, currentRelative, target);
                renames.Add((currentRelative, target));
            }
            // A blocked subtree is deliberately left in its previous state.
            Execute("CREATE TEMP TABLE IF NOT EXISTS protected_paths(path TEXT NOT NULL COLLATE NOCASE, prefix TEXT NOT NULL); DELETE FROM protected_paths;");
            foreach (var path in protectedPaths) Execute("INSERT INTO protected_paths(path,prefix) VALUES($path,$prefix)", ("$path", path), ("$prefix", Like(path) + Path.DirectorySeparatorChar + "%"));
            if (!protectedPaths.Contains(""))
                Execute("UPDATE entries SET missing=1 WHERE library_id=$lib AND seen_scan<>$run AND NOT EXISTS(SELECT 1 FROM protected_paths p WHERE entries.relative_path=p.path OR entries.relative_path LIKE p.prefix ESCAPE '|')", ("$lib", library.Id), ("$run", run));
            Execute("UPDATE projects SET missing=COALESCE((SELECT e.missing FROM entries e WHERE e.library_id=projects.library_id AND e.relative_path=projects.relative_path),missing),is_file=COALESCE((SELECT 1-e.is_directory FROM entries e WHERE e.library_id=projects.library_id AND e.relative_path=projects.relative_path),is_file) WHERE library_id=$lib", ("$lib", library.Id));
            });
            _searchSnapshots.Remove(library.Id);
            _metadataSearchSnapshots.Remove(library.Id);
        }
    }
    internal void CompleteRefresh(LibraryInfo library, string run, IReadOnlyCollection<string> directoryScopes, IReadOnlyCollection<string> protectedPaths)
    {
        lock (_gate)
        {
            var root = Scalar<string>("SELECT root_path FROM libraries WHERE id=$id", ("$id", library.Id));
            if (string.IsNullOrEmpty(root) || !Path.GetFullPath(root).TrimEnd('\\').Equals(Path.GetFullPath(library.RootPath).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
            InTransaction(() =>
            {
                Execute("CREATE TEMP TABLE IF NOT EXISTS refresh_scopes(path TEXT NOT NULL COLLATE NOCASE,prefix TEXT NOT NULL); DELETE FROM refresh_scopes;");
                Execute("CREATE TEMP TABLE IF NOT EXISTS protected_paths(path TEXT NOT NULL COLLATE NOCASE,prefix TEXT NOT NULL); DELETE FROM protected_paths;");
                foreach (var scope in directoryScopes) Execute("INSERT INTO refresh_scopes(path,prefix) VALUES($path,$prefix)", ("$path", scope), ("$prefix", Like(scope) + Path.DirectorySeparatorChar + "%"));
                foreach (var path in protectedPaths) Execute("INSERT INTO protected_paths(path,prefix) VALUES($path,$prefix)", ("$path", path), ("$prefix", Like(path) + Path.DirectorySeparatorChar + "%"));
                if (!protectedPaths.Contains(""))
                    Execute("UPDATE entries SET missing=1 WHERE library_id=$lib AND seen_scan<>$run AND EXISTS(SELECT 1 FROM refresh_scopes s WHERE entries.relative_path=s.path OR entries.relative_path LIKE s.prefix ESCAPE '|') AND NOT EXISTS(SELECT 1 FROM protected_paths p WHERE entries.relative_path=p.path OR entries.relative_path LIKE p.prefix ESCAPE '|')", ("$lib", library.Id), ("$run", run));
                Execute("UPDATE projects SET missing=COALESCE((SELECT e.missing FROM entries e WHERE e.library_id=projects.library_id AND e.relative_path=projects.relative_path),missing),is_file=COALESCE((SELECT 1-e.is_directory FROM entries e WHERE e.library_id=projects.library_id AND e.relative_path=projects.relative_path),is_file) WHERE library_id=$lib", ("$lib", library.Id));
            });
            _searchSnapshots.Remove(library.Id);
        }
    }

    public void Backup(string destination)
    {
        destination = Path.GetFullPath(destination);
        if (destination.Equals(DatabasePath, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("备份位置不能是当前管理数据库。");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        lock (_gate)
        {
            using var target = Open(destination);
            _connection.BackupDatabase(target);
        }
    }
    public void BackupDaily()
    {
        var directory = Path.Combine(Path.GetDirectoryName(DatabasePath)!, "Backups");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"worklibrary-{DateTime.Now:yyyy-MM-dd}.sqlite");
        if (!File.Exists(path)) Backup(path);
        foreach (var old in Directory.EnumerateFiles(directory, "worklibrary-????-??-??.sqlite").OrderByDescending(Path.GetFileName).Skip(7)) File.Delete(old);
    }
    public void Restore(string source)
    {
        source = Path.GetFullPath(source);
        if (source.Equals(DatabasePath, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("请选择备份文件。");
        var candidate = DatabasePath + ".restore-" + Guid.NewGuid().ToString("N");
        using (var imported = Open(source, SqliteOpenMode.ReadOnly))
        {
            using var check = imported.CreateCommand();
            check.CommandText = "PRAGMA integrity_check;";
            if (!string.Equals(check.ExecuteScalar()?.ToString(), "ok", StringComparison.Ordinal)) throw new InvalidDataException("备份文件校验失败，当前资料库未改变。");
            check.CommandText = "PRAGMA user_version;";
            var version = Convert.ToInt32(check.ExecuteScalar());
            if (version is < 1 or > 2) throw new InvalidDataException("备份版本不兼容。");
            var requiredColumns = new Dictionary<string, string[]>
            {
                ["libraries"] = ["id", "name", "root_path", "technical_path"],
                ["entries"] = ["library_id", "relative_path", "parent_path", "name", "is_directory", "length", "modified_utc", "missing", "identity", "seen_scan"],
                ["metadata"] = ["library_id", "relative_path", "tags", "notes", "favorite"],
                ["projects"] = ["id", "library_id", "relative_path", "display_name", "year", "month", "types", "status", "customer", "region", "tags", "notes", "missing"],
                ["categories"] = ["id", "project_id", "name"],
                ["links"] = ["id", "category_id", "relative_path"],
                ["logs"] = ["id", "time_utc", "library_id", "kind", "source", "destination", "status", "detail"]
            };
            foreach (var (table, columns) in requiredColumns)
            {
                check.CommandText = $"PRAGMA table_info({table});";
                check.Parameters.Clear();
                var present = new HashSet<string>(StringComparer.Ordinal);
                using var reader = check.ExecuteReader();
                while (reader.Read()) present.Add(reader.GetString(1));
                if (columns.Any(column => !present.Contains(column))) throw new InvalidDataException("备份数据库结构不完整，当前资料库未改变。");
                if (version == 2 && table == "projects" && !present.Contains("is_file")) throw new InvalidDataException("备份项目类型信息不完整。");
            }
            check.CommandText = "PRAGMA foreign_key_check;";
            using (var reader = check.ExecuteReader()) if (reader.Read()) throw new InvalidDataException("备份管理关系校验失败。");
            using var target = Open(candidate);
            imported.BackupDatabase(target);
        }
        lock (_gate)
        {
            var rollback = DatabasePath + $".before-restore-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.sqlite";
            Execute("PRAGMA wal_checkpoint(TRUNCATE);");
            _connection.Dispose();
            try
            {
                File.Move(DatabasePath, rollback);
                File.Move(candidate, DatabasePath);
                _connection = Open(DatabasePath);
                Initialize();
                _searchSnapshots.Clear();
                _metadataSearchSnapshots.Clear();
            }
            catch
            {
                _connection?.Dispose();
                if (File.Exists(rollback)) File.Move(rollback, DatabasePath, true);
                _connection = Open(DatabasePath);
                _searchSnapshots.Clear();
                _metadataSearchSnapshots.Clear();
                throw;
            }
        }
    }
    public void Dispose() { lock (_gate) _connection.Dispose(); }
}
