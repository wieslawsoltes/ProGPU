using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

const string SkiaToken = "0738eb9f132ed756";
var skiaCeiling = new Version(4, 151, 0, 0);

if (args.Length != 2)
{
    throw new ArgumentException(
        "Usage: ProGpuBinaryCompatibilityHost " +
        "<SkiaSharp> <consumer.dll>.");
}

var contractKind = args[0];
var consumerPath = Path.GetFullPath(args[1]);
var referenceToken = contractKind switch
{
    "SkiaSharp" => SkiaToken,
    _ => throw new ArgumentException($"Unknown contract kind '{contractKind}'.")
};
Version referenceVersion;

using (var stream = File.OpenRead(consumerPath))
using (var peReader = new PEReader(stream))
{
    referenceVersion = ReadAssemblyReference(
        peReader.GetMetadataReader(),
        contractKind,
        referenceToken);
}

var supportedReference =
    referenceVersion.Major is 2 or 3 or 4 &&
    referenceVersion <= skiaCeiling;
if (!supportedReference)
{
    throw new InvalidOperationException(
        $"{contractKind} {referenceVersion} is outside the supported range.");
}

var consumer = AssemblyLoadContext.Default.LoadFromAssemblyPath(consumerPath);
var consumerTypeName =
    "OfficialBinaryCompatibilityConsumer.SkiaSharpCompatibilityConsumer";
var probe = consumer
    .GetType(consumerTypeName, throwOnError: true)!
    .GetMethod("Probe", BindingFlags.Public | BindingFlags.Static)!;
var result = (string?)probe.Invoke(null, null);
var expected = $"SkiaSharp|{SkiaToken}|True";
if (!string.Equals(result, expected, StringComparison.Ordinal))
{
    throw new InvalidOperationException(
        $"Compatibility probe returned '{result}', expected '{expected}'.");
}

var skia = Assembly.Load(
    "SkiaSharp, Version=4.151.0.0, Culture=neutral, " +
    $"PublicKeyToken={SkiaToken}");
AssertIdentity(
    skia.GetName(),
    "SkiaSharp",
    skiaCeiling,
    SkiaToken);

Console.WriteLine(
    $"Unmodified {contractKind} {referenceVersion} consumer executed " +
    "against the universal ProGPU compatibility identity.");
return;

static Version ReadAssemblyReference(
    MetadataReader metadata,
    string expectedName,
    string expectedToken)
{
    foreach (var handle in metadata.AssemblyReferences)
    {
        var reference = metadata.GetAssemblyReference(handle);
        if (!string.Equals(
                metadata.GetString(reference.Name),
                expectedName,
                StringComparison.Ordinal))
        {
            continue;
        }

        var token = Convert.ToHexString(
            metadata.GetBlobBytes(reference.PublicKeyOrToken))
            .ToLowerInvariant();
        if (token != expectedToken)
        {
            throw new InvalidOperationException(
                $"{expectedName} AssemblyRef is {reference.Version}/{token}, " +
                $"expected token {expectedToken}.");
        }

        return reference.Version;
    }

    throw new InvalidOperationException(
        $"Consumer has no {expectedName} AssemblyRef.");
}

static void AssertIdentity(
    AssemblyName identity,
    string expectedName,
    Version expectedVersion,
    string expectedToken)
{
    var token = Convert.ToHexString(identity.GetPublicKeyToken() ?? [])
        .ToLowerInvariant();
    if (identity.Name != expectedName ||
        identity.Version != expectedVersion ||
        token != expectedToken)
    {
        throw new InvalidOperationException(
            $"Loaded {identity.FullName}, expected " +
            $"{expectedName}, Version={expectedVersion}, " +
            $"PublicKeyToken={expectedToken}.");
    }
}
