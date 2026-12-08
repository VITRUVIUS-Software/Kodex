using System.IO.Compression;
using System.Text;

namespace Kodex.Library;

public static class Archives
{
    // A name without the UTF-8 flag is in the OEM code page of the Windows that packed it ("Сжатая папка"): 866 for Russian.
    // Read as anything else, "СП РК" becomes "�� ��", and two names can become one.
    private static readonly Encoding names = CodePagesEncodingProvider.Instance.GetEncoding(866)!;

    /// <summary>Opens a ZIP of the library. The scanner and the download must read names the same way: an entry is found by its name.</summary>
    public static ZipArchive Open(string path) => ZipFile.Open(path, ZipArchiveMode.Read, names);

    /// <summary>The name was read before the code page was known.</summary>
    public static bool Garbled(string? entry) => entry?.Contains('\uFFFD') == true;
}
