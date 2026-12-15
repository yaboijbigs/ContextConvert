using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ContextConvert.Worker;

internal static class SvgInput
{
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";
    private static readonly Regex ExternalCssReference = new(
        """@import\b|url\s*\((?!\s*['"]?#)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static async Task<string> ReadAsync(string path, CancellationToken cancellationToken)
    {
        // Only pass the parsed drawing to the renderer, without a base filename, DTD or stylesheet PI.
        var settings = new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreProcessingInstructions = true,
            IgnoreComments = true,
            MaxCharactersInDocument = 64 * 1024 * 1024
        };
        await using var file = File.OpenRead(path);
        using var reader = XmlReader.Create(file, settings);
        var drawing = await XDocument.LoadAsync(reader, LoadOptions.PreserveWhitespace, cancellationToken)
            .ConfigureAwait(false);
        var root = drawing.Root;
        if (root is null || root.Name.LocalName != "svg" ||
            root.Name.NamespaceName is not ("" or "http://www.w3.org/2000/svg"))
        {
            throw new InvalidDataException("The file does not contain an SVG drawing.");
        }

        foreach (var element in root.DescendantsAndSelf())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (element.Name.LocalName == "style")
            {
                CheckStyle(element.Value);
            }
            foreach (var attribute in element.Attributes())
            {
                if (attribute.Name.LocalName == "href" && element.Name.LocalName != "a")
                {
                    var value = attribute.Value.Trim();
                    if (value.Length > 0 && !value.StartsWith('#') &&
                        !value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("Embed linked files in the SVG before converting it.");
                    }
                }
                else if (attribute.Name.Namespace == XNamespace.None)
                {
                    CheckStyle(attribute.Value);
                }
            }

            // The bundled librsvg understands the SVG 1.1 spelling of SVG 2 references.
            if (element.Attribute("href") is { } href)
            {
                root.SetAttributeValue(XNamespace.Xmlns + "xlink", XLink.NamespaceName);
                element.SetAttributeValue(XLink + "href", href.Value);
                href.Remove();
            }
            element.Attribute(XNamespace.Xml + "base")?.Remove();
        }
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private static void CheckStyle(string value)
    {
        if (ExternalCssReference.IsMatch(value))
        {
            throw new InvalidDataException("Embed external styles and images in the SVG before converting it.");
        }
    }
}
