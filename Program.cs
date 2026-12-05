// ============================================================
// DupeFinder — localizador de arquivos duplicados, em C#.
//
// Uso:
//   dotnet run -- <pastas...> [opções]
//   dotnet run -- . --min-size 4096 --json
//   dotnet run -- . --delete --yes
//
// Estratégia: agrupa por tamanho (barato) e só então calcula SHA-256
// dos candidatos. Evita hashear o disco inteiro sem necessidade.
// ============================================================

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DupeFinder;

internal static class Program
{
    private sealed record Options(
        List<string> Roots,
        long MinSize,
        bool Json,
        bool Delete,
        bool Yes,
        bool IncludeHidden);

    private sealed class FileEntry
    {
        public required string Path { get; init; }
        public long Size { get; init; }
        public string Hash { get; set; } = "";
    }

    private static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (Exception)
        {
            // Console sem suporte a UTF-8: segue com o padrão.
        }

        Options? options;
        try
        {
            options = ParseArgs(args);
        }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine($"erro: {error.Message}");
            Console.Error.WriteLine("use --help para ver as opções");
            return 2;
        }

        if (options is null)
        {
            return 0;
        }

        var missing = options.Roots.Where(root => !Directory.Exists(root)).ToList();
        if (missing.Count > 0)
        {
            foreach (string root in missing)
            {
                Console.Error.WriteLine($"erro: pasta não encontrada: {root}");
            }
            return 2;
        }

        var timer = Stopwatch.StartNew();
        List<FileEntry> files = CollectFiles(options);

        // 1. Agrupa por tamanho.
        var bySize = files
            .Where(file => file.Size >= options.MinSize)
            .GroupBy(file => file.Size)
            .Where(group => group.Count() > 1)
            .ToList();

        // 2. Hasheia apenas os candidatos e agrupa por hash.
        var duplicates = new List<(long Size, List<string> Paths)>();
        foreach (var group in bySize)
        {
            var byHash = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (FileEntry file in group)
            {
                file.Hash = HashFile(file.Path);
                if (file.Hash.Length == 0)
                {
                    continue;
                }
                if (!byHash.TryGetValue(file.Hash, out List<string>? list))
                {
                    list = new List<string>();
                    byHash[file.Hash] = list;
                }
                list.Add(file.Path);
            }

            foreach (var entry in byHash)
            {
                if (entry.Value.Count > 1)
                {
                    entry.Value.Sort(StringComparer.OrdinalIgnoreCase);
                    duplicates.Add((group.Key, entry.Value));
                }
            }
        }

        timer.Stop();

        duplicates.Sort((a, b) => b.Size.CompareTo(a.Size));

        long wasted = duplicates.Sum(entry => entry.Size * (entry.Paths.Count - 1));
        int redundant = duplicates.Sum(entry => entry.Paths.Count - 1);

        if (options.Json)
        {
            var payload = new
            {
                scanned = files.Count,
                groups = duplicates.Count,
                redundant,
                wasted_bytes = wasted,
                elapsed_ms = Math.Round(timer.Elapsed.TotalMilliseconds, 1),
                duplicates = duplicates.Select(entry => new
                {
                    size = entry.Size,
                    hash = HashFile(entry.Paths[0]),
                    paths = entry.Paths,
                }),
            };
            Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
        }
        else
        {
            PrintReport(duplicates, files.Count, timer.Elapsed);
        }

        if (options.Delete && duplicates.Count > 0)
        {
            return DeleteDuplicates(duplicates, options.Yes);
        }

        return duplicates.Count > 0 ? 1 : 0;
    }

    // ---------- coleta ----------

    private static List<FileEntry> CollectFiles(Options options)
    {
        var files = new List<FileEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var walk = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = options.IncludeHidden
                ? FileAttributes.System
                : FileAttributes.System | FileAttributes.Hidden,
            ReturnSpecialDirectories = false,
        };

        foreach (string root in options.Roots)
        {
            IEnumerable<string> paths;
            try
            {
                paths = Directory.EnumerateFiles(Path.GetFullPath(root), "*", walk);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"aviso: não foi possível ler {root}: {error.Message}");
                continue;
            }

            foreach (string path in paths)
            {
                string full;
                long size;
                try
                {
                    full = Path.GetFullPath(path);
                    var info = new FileInfo(full);
                    if (!info.Exists)
                    {
                        continue;
                    }
                    size = info.Length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                if (size == 0 && options.MinSize == 0)
                {
                    // Arquivos vazios são todos idênticos; não valem um grupo.
                    continue;
                }

                if (seen.Add(full))
                {
                    files.Add(new FileEntry { Path = full, Size = size });
                }
            }
        }

        return files;
    }

    private static string HashFile(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 1 << 20,
                FileOptions.SequentialScan);
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(stream);
            return Convert.ToHexString(hash);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    // ---------- relatório ----------

    private static void PrintReport(
        List<(long Size, List<string> Paths)> duplicates,
        int scanned,
        TimeSpan elapsed)
    {
        Console.WriteLine();
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("  DupeFinder");
        Console.ResetColor();
        Console.WriteLine("  ─────────────────────────────────────────────");

        if (duplicates.Count == 0)
        {
            Console.WriteLine($"  nenhum duplicado entre {scanned} arquivo(s) · {elapsed.TotalSeconds:0.00}s");
            Console.WriteLine();
            return;
        }

        int groupNumber = 0;
        foreach (var entry in duplicates)
        {
            groupNumber += 1;
            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"  #{groupNumber}  {FormatSize(entry.Size)}  ×{entry.Paths.Count}");
            Console.ResetColor();

            for (int index = 0; index < entry.Paths.Count; index++)
            {
                string marker = index == 0 ? "manter" : "duplicado";
                Console.ForegroundColor = index == 0 ? ConsoleColor.Green : ConsoleColor.DarkGray;
                Console.Write($"    [{marker,-9}] ");
                Console.ResetColor();
                Console.WriteLine(entry.Paths[index]);
            }
        }

        long wasted = duplicates.Sum(entry => entry.Size * (entry.Paths.Count - 1));
        int redundant = duplicates.Sum(entry => entry.Paths.Count - 1);

        Console.WriteLine();
        Console.WriteLine("  ─────────────────────────────────────────────");
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine($"  {duplicates.Count} grupo(s) · {redundant} cópia(s) · {FormatSize(wasted)} recuperáveis");
        Console.WriteLine($"  {scanned} arquivo(s) varridos em {elapsed.TotalSeconds:0.00}s");
        Console.ResetColor();
        Console.WriteLine();
    }

    private static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit += 1;
        }
        return string.Create(CultureInfo.InvariantCulture, $"{value:0.##} {units[unit]}");
    }

    // ---------- remoção ----------

    private static int DeleteDuplicates(
        List<(long Size, List<string> Paths)> duplicates,
        bool assumeYes)
    {
        int candidates = duplicates.Sum(entry => entry.Paths.Count - 1);

        if (!assumeYes)
        {
            Console.Write($"  remover {candidates} cópia(s), mantendo a primeira de cada grupo? [s/N] ");
            string? answer = Console.ReadLine();
            if (answer is null || !answer.Trim().StartsWith("s", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("  cancelado");
                return 0;
            }
        }

        int removed = 0;
        long freed = 0;

        foreach (var entry in duplicates)
        {
            for (int index = 1; index < entry.Paths.Count; index++)
            {
                string path = entry.Paths[index];
                try
                {
                    File.Delete(path);
                    removed += 1;
                    freed += entry.Size;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"  falha ao remover {path}: {error.Message}");
                }
            }
        }

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine($"  removidas {removed} cópia(s) · {FormatSize(freed)} liberados");
        Console.ResetColor();
        return 0;
    }

    // ---------- argumentos ----------

    private static Options? ParseArgs(string[] args)
    {
        var roots = new List<string>();
        long minSize = 1;
        bool json = false;
        bool delete = false;
        bool yes = false;
        bool includeHidden = false;

        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index];

            string NextValue()
            {
                if (index + 1 >= args.Length)
                {
                    throw new ArgumentException($"faltou valor para {arg}");
                }
                return args[++index];
            }

            switch (arg)
            {
                case "-h":
                case "--help":
                    PrintHelp();
                    return null;

                case "-m":
                case "--min-size":
                    if (!long.TryParse(NextValue(), out minSize) || minSize < 0)
                    {
                        throw new ArgumentException("--min-size deve ser um inteiro >= 0");
                    }
                    break;

                case "--json":
                    json = true;
                    break;

                case "-d":
                case "--delete":
                    delete = true;
                    break;

                case "-y":
                case "--yes":
                    yes = true;
                    break;

                case "--include-hidden":
                    includeHidden = true;
                    break;

                default:
                    if (arg.StartsWith('-') && arg.Length > 1)
                    {
                        throw new ArgumentException($"opção desconhecida: {arg}");
                    }
                    roots.Add(arg);
                    break;
            }
        }

        if (roots.Count == 0)
        {
            roots.Add(Directory.GetCurrentDirectory());
        }

        if (delete && json)
        {
            throw new ArgumentException("--delete e --json não podem ser usados juntos");
        }

        return new Options(roots, minSize, json, delete, yes, includeHidden);
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            DupeFinder — localizador de arquivos duplicados

            Uso:
              dotnet run -- <pastas...> [opções]
              dupefinder <pastas...> [opções]

            Opções:
              -m, --min-size <bytes>   ignora arquivos menores (padrão: 1)
              -d, --delete             remove cópias, mantendo a primeira
              -y, --yes                não pede confirmação ao remover
                  --json               saída em JSON
                  --include-hidden     inclui arquivos ocultos
              -h, --help               esta ajuda

            Códigos de saída:
              0  nenhum duplicado (ou remoção concluída)
              1  duplicados encontrados, nada removido
              2  erro de uso

            Exemplos:
              dupefinder .
              dupefinder C:\Fotos D:\Backup --min-size 1048576
              dupefinder . --delete --yes
              dupefinder . --json
            """);
    }
}
