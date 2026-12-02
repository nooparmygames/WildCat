using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed record Operation(string Id, string Group, string Name, string Request, string Response);

internal static class Program
{
    private static readonly Regex Identifier = new("^[A-Z][A-Za-z0-9]*$");
    private static readonly Regex OperationId = new("^[a-z0-9]+(?:[.-][a-z0-9]+)*$");

    public static int Main(string[] args)
    {
        bool verify = args.Length == 7 && args[6] == "--verify";
        if (args.Length != 6 && !verify)
        {
            Console.Error.WriteLine("Usage: WildCat.ModuleGen <schema executable> <schema file> <operations json> <shared directory> <server directory> <unreal directory> [--verify]");
            return 2;
        }

        try
        {
            Generate(args, verify);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                      InvalidOperationException or JsonException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"Module generation failed: {error.Message}");
            return 1;
        }
    }

    private static void Generate(string[] args, bool verify)
    {
        string schemaPath = Path.GetFullPath(args[1]);
        string schemaName = Path.GetFileNameWithoutExtension(schemaPath);
        if (!Identifier.IsMatch(schemaName))
            throw new InvalidOperationException("Give the .schema file a PascalCase name.");

        string contractJson = File.ReadAllText(args[2]);
        using var manifest = JsonDocument.Parse(contractJson);
        var root = manifest.RootElement;
        var codeNamespace = root.TryGetProperty("namespace", out var namespaceProperty)
            ? namespaceProperty.GetString()
            : null;
        if (codeNamespace is null || codeNamespace.Split('.').Any(segment => !Identifier.IsMatch(segment)))
            throw new InvalidOperationException("The manifest needs a PascalCase adapter namespace.");

        List<Operation> operations = [];
        if (root.TryGetProperty("operations", out var operationProperty))
        {
            operations = JsonSerializer.Deserialize<List<Operation>>(operationProperty.GetRawText(),
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, RespectNullableAnnotations = true,
                    RespectRequiredConstructorParameters = true })
                ?? throw new InvalidOperationException("The operations array cannot be null.");
        }

        string version = Run(args[0], "version").Trim();
        if (!version.StartsWith("schema v3.0.18 ", StringComparison.Ordinal))
            throw new InvalidOperationException($"Expected schema v3.0.18, received '{version}'.");

        var temp = Directory.CreateTempSubdirectory("wildcat-module-");
        try
        {
            string shared = Path.Combine(temp.FullName, "shared");
            string server = Path.Combine(temp.FullName, "server");
            string cpp = Path.Combine(temp.FullName, "cpp");
            Directory.CreateDirectory(shared);
            Directory.CreateDirectory(server);
            Directory.CreateDirectory(cpp);
            Run(args[0], "generate", "--lang", "unity", "--out", shared, schemaPath);
            Run(args[0], "generate", "--lang", "cpp", "--out", cpp, schemaPath);

            string cs = File.ReadAllText(Path.Combine(shared, $"{schemaName}.cs"));
            string cppHeader = File.ReadAllText(Path.Combine(cpp, $"{schemaName}.h"));
            string schemaCsNamespace = MatchValue(cs, @"(?m)^namespace ([A-Za-z0-9_.]+)\s*$");
            string schemaCppNamespace = MatchValue(cppHeader, @"(?m)^namespace ([A-Za-z0-9_:]+) \{");
            var types = Regex.Matches(cs, @"(?m)^        public static bool Read([A-Za-z0-9_]+)\(ReadStream stream, ref \1 value\)")
                .Select(match => match.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            Validate(operations, types, cs);

            File.WriteAllText(Path.Combine(shared, $"{schemaName}Client.g.cs"), Bindings.Client(codeNamespace, schemaCsNamespace, operations));
            File.WriteAllText(Path.Combine(server, $"{schemaName}Server.g.cs"), Bindings.Server(codeNamespace, schemaCsNamespace, schemaName, operations));
            File.WriteAllText(Path.Combine(cpp, $"{schemaName}Operations.h"), Bindings.Unreal(schemaCppNamespace, schemaName, operations));
            ViewBindings.Generate(contractJson, codeNamespace, schemaCsNamespace, schemaCppNamespace, schemaName,
                shared, server, cpp, types, cs);

            string owner = $"{schemaName}.schema ({schemaCppNamespace})";
            Publish(shared, args[3], owner, "shared", verify);
            Publish(server, args[4], owner, "server", verify);
            Publish(cpp, args[5], owner, "unreal", verify);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static string MatchValue(string source, string pattern)
    {
        var match = Regex.Match(source, pattern);
        return match.Success ? match.Groups[1].Value
            : throw new InvalidOperationException("Couldn't find the namespace in the schema compiler output.");
    }

    private static void Validate(List<Operation> operations, HashSet<string> types, string cs)
    {
        var identities = new HashSet<string>(StringComparer.Ordinal);
        var registrationMethods = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in operations)
        {
            if (operation is null || operation.Id.Length > 96 || !OperationId.IsMatch(operation.Id)
                || !Identifier.IsMatch(operation.Group) || !Identifier.IsMatch(operation.Name))
                throw new InvalidOperationException("Operations need a stable lowercase id and PascalCase group and method names.");
            if (!identities.Add(operation.Id) || !registrationMethods.Add(operation.Group + operation.Name))
                throw new InvalidOperationException($"Duplicate operation id or method '{operation.Id}'.");

            foreach (string type in new[] { operation.Request, operation.Response })
            {
                if (!types.Contains(type))
                    throw new InvalidOperationException($"'{operation.Id}' references unknown schema type '{type}'.");
                var maxBytes = Regex.Match(cs, $@"public const int {Regex.Escape(type)}MaxBytes = ([0-9]+);");
                if (!maxBytes.Success || !int.TryParse(maxBytes.Groups[1].Value, out int size) || size > 65536)
                    throw new InvalidOperationException($"'{operation.Id}' type '{type}' may exceed 64 KiB.");
            }
        }
    }

    private static void Publish(string source, string destination, string owner, string surface, bool verify)
    {
        if (!verify)
            Directory.CreateDirectory(destination);
        else if (!Directory.Exists(destination))
            throw new InvalidOperationException($"Generated directory is missing: {destination}");

        const string generatedBanner = "// Generated by WildCat.ModuleGen.";
        string ownership = $"{generatedBanner} Owner: {owner}, {surface}.";
        string[] files = Directory.GetFiles(source);
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var expected = files.Select(Path.GetFileName).ToHashSet(pathComparer);

        foreach (string file in files)
        {
            string target = Path.Combine(destination, Path.GetFileName(file));
            string content = File.ReadAllText(file).ReplaceLineEndings("\n");
            content = Regex.Replace(content, @"(?m)(?:^[ \t]*|(?<=;)[ \t]+)//[^\n]*", match => match.Value
                .Replace("\u2014", "-").Replace("\u00a7", "section ").Replace("\u2019", "'"));
            string firstLine = FirstLine(content);
            bool isBinding = firstLine.StartsWith(generatedBanner, StringComparison.Ordinal);
            string published = isBinding ? ownership + "\n" + content : content;
            string? existing = File.Exists(target) ? File.ReadAllText(target).ReplaceLineEndings("\n") : null;
            if (existing == published)
                continue;
            if (verify)
                throw new InvalidOperationException($"Generated file is missing or stale: {target}");
            if (existing != null && ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0 ||
                (isBinding ? FirstLine(existing) != ownership && existing != content : FirstLine(existing) != firstLine)))
                throw new InvalidOperationException($"Generated file would overwrite an unrelated file: {target}");
            File.WriteAllText(target, published);
        }

        foreach (string file in Directory.EnumerateFiles(destination))
        {
            if (expected.Contains(Path.GetFileName(file)) || !(file.EndsWith(".g.cs", StringComparison.Ordinal) ||
                file.EndsWith(".h", StringComparison.Ordinal)) ||
                (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                continue;
            bool stale;
            using (var reader = File.OpenText(file))
                stale = reader.ReadLine() == ownership;
            if (!stale)
                continue;
            if (verify)
                throw new InvalidOperationException($"Unexpected generated file: {file}");
            File.Delete(file);
        }
    }

    private static string FirstLine(string text)
    {
        int end = text.IndexOf('\n');
        return end < 0 ? text : text[..end];
    }

    private static string Run(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start schema compiler.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(stderr.GetAwaiter().GetResult().Trim());
        return stdout.GetAwaiter().GetResult();
    }
}
