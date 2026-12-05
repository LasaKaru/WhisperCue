using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace HelaO2WhisperCue.Services;

/// <summary>Reads plain text from .txt, .md and .docx files (no Office installation needed).</summary>
public static class DocumentTextLoader
{
    public const string FileDialogFilter = "CV / JD documents (*.txt;*.md;*.docx)|*.txt;*.md;*.docx|All files (*.*)|*.*";

    private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static async Task<string> LoadAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("File not found.", path);

        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".docx" => await Task.Run(() => ReadDocx(path), ct).ConfigureAwait(false),
            ".doc" or ".pdf" => throw new NotSupportedException("Please save the document as .docx, .txt or .md first (or paste the text)."),
            _ => await File.ReadAllTextAsync(path, ct).ConfigureAwait(false),
        };
    }

    private static string ReadDocx(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.GetEntry("word/document.xml") ?? throw new InvalidDataException("Not a valid .docx file (word/document.xml missing).");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = false });

        var sb = new StringBuilder();
        reader.Read();
        while (!reader.EOF)
        {
            bool isWord = reader.NamespaceURI == WordNamespace;
            if (isWord && reader.NodeType == XmlNodeType.Element && reader.LocalName == "t" && !reader.IsEmptyElement)
            {
                // Advances past </w:t> itself, so skip the Read() below.
                sb.Append(reader.ReadElementContentAsString());
                continue;
            }

            if (isWord && reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.LocalName)
                {
                    case "tab":
                        sb.Append('\t');
                        break;
                    case "br":
                    case "cr":
                        sb.AppendLine();
                        break;
                }
            }
            else if (isWord && reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "p")
            {
                sb.AppendLine();
            }

            reader.Read();
        }

        // Collapse runs of 3+ blank lines.
        string text = sb.ToString().Replace("\r\n", "\n");
        while (text.Contains("\n\n\n", StringComparison.Ordinal)) text = text.Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
        return text.Replace("\n", Environment.NewLine).Trim();
    }
}
