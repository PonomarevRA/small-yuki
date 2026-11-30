using System.Security.Cryptography;
using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.ModelSetup;

/// <summary>Downloads and verifies the local GGUF model declared in the bundled manifest.</summary>
public sealed class ModelDownloadService(IHttpClientFactory httpClientFactory)
{
    /// <summary>Downloads to a partial file and verifies it before atomically replacing the destination.</summary>
    public async Task DownloadAsync(
        ModelManifest manifest,
        string destinationPath,
        IProgress<(long Received, long? Total)> progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        var partialPath = destinationPath + ".partial";
        if (File.Exists(partialPath))
        {
            File.Delete(partialPath);
        }

        var client = httpClientFactory.CreateClient("model-download");
        using var response = await client.GetAsync(manifest.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var totalBytes = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var destination = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long received = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            received += read;
            progress.Report((received, totalBytes));
        }

        await destination.FlushAsync(cancellationToken);
        destination.Close();
        if (manifest.SizeBytes is not null && received != manifest.SizeBytes)
            throw new InvalidOperationException("Размер скачанной модели не совпадает с каталогом.");
        await VerifySha256Async(partialPath, manifest.Sha256, cancellationToken);
        File.Move(partialPath, destinationPath, overwrite: true);
    }

    /// <summary>Rejects corrupted or substituted weights against the bundled SHA-256 before loading them.</summary>
    public static async Task VerifySha256Async(string filePath, string expectedSha256, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        var actual = Convert.ToHexString(hash).ToLowerInvariant();
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Downloaded model checksum does not match model-manifest.json.");
        }
    }
}
