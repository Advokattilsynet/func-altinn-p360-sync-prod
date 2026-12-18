using Microsoft.Extensions.Logging;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace func_altinn_p360_sync_prod.Services;

public class PdfMergeService
{
    private readonly ILogger<PdfMergeService> _logger;

    public PdfMergeService(ILogger<PdfMergeService> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Merges the given PDFs into one document. Files that cannot be opened for import (e.g. encrypted PDFs
    /// requiring an owner password) are left out of the merge and returned in <c>Unmergeable</c> so the caller
    /// can upload them separately.
    /// </summary>
    public (byte[]? Merged, List<(string Filename, byte[] Bytes)> Unmergeable) MergePdfDocuments(IEnumerable<(string Filename, byte[] Bytes)>? pdfFiles)
    {
        var unmergeable = new List<(string Filename, byte[] Bytes)>();

        if (pdfFiles == null)
        {
            return (null, unmergeable);
        }

        var fileList = pdfFiles.Where(f => f.Bytes != null && f.Bytes.Length > 0).ToList();

        if (fileList.Count == 0)
        {
            return (null, unmergeable);
        }

        if (fileList.Count == 1)
        {
            _logger.LogInformation($"Only one PDF found ({fileList[0].Filename}), no merging required.");
            return (fileList[0].Bytes, unmergeable);
        }

        // Separate out files PDFsharp cannot import (password protected / encrypted with restrictions)
        var mergeable = new List<(string Filename, byte[] Bytes)>();
        foreach (var file in fileList)
        {
            if (CanImport(file))
            {
                mergeable.Add(file);
            }
            else
            {
                unmergeable.Add(file);
            }
        }

        if (mergeable.Count == 0)
        {
            return (null, unmergeable);
        }

        if (mergeable.Count == 1)
        {
            _logger.LogInformation($"Only one mergeable PDF ({mergeable[0].Filename}), no merging required.");
            return (mergeable[0].Bytes, unmergeable);
        }

        // Place the last file (the filled out form) first, followed by the preceding files in their original order
        var reorderedList = new List<(string Filename, byte[] Bytes)> { mergeable[^1] };
        reorderedList.AddRange(mergeable.Take(mergeable.Count - 1));

        _logger.LogInformation($"Merging {reorderedList.Count} PDFs into a single document. First file placed: {reorderedList[0].Filename}");

        using var outputDocument = new PdfDocument();

        for (int fileIndex = 0; fileIndex < reorderedList.Count; fileIndex++)
        {
            var file = reorderedList[fileIndex];

            try
            {
                using var stream = new MemoryStream(file.Bytes);
                using var inputDocument = PdfReader.Open(stream, PdfDocumentOpenMode.Import);

                PdfPage? firstPage = null;

                for (int i = 0; i < inputDocument.PageCount; i++)
                {
                    var inputPage = inputDocument.Pages[i];

                    // Annotations (links, form widgets) can reference objects outside the page being imported
                    // (e.g. destinations on other pages), which makes PDFsharp throw "The given key '0 0' was not present
                    // in the dictionary" during import. They aren't needed in the merged archive copy.
                    if (inputPage.Elements.ContainsKey("/Annots"))
                    {
                        inputPage.Elements.Remove("/Annots");
                    }

                    var page = outputDocument.AddPage(inputPage);

                    if (i == 0)
                    {
                        firstPage = page;
                    }
                }

                if (firstPage != null)
                {
                    var bookmarkTitle = GetBookmarkTitle(file.Filename, fileIndex + 1);
                    outputDocument.Outlines.Add(bookmarkTitle, firstPage);

                    _logger.LogInformation($"Added bookmark '{bookmarkTitle}' pointing to page {outputDocument.PageCount - inputDocument.PageCount + 1}");
                }

                _logger.LogInformation($"Appended {inputDocument.PageCount} pages from {file.Filename}");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Failed to append PDF {file.Filename} during merge.");
                throw;
            }
        }

        using var outputStream = new MemoryStream();
        outputDocument.Save(outputStream, false);
        return (outputStream.ToArray(), unmergeable);
    }

    private bool CanImport((string Filename, byte[] Bytes) file)
    {
        try
        {
            using var stream = new MemoryStream(file.Bytes);
            using var _ = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
            return true;
        }
        catch (PdfReaderException ex)
        {
            _logger.LogWarning($"PDF {file.Filename} cannot be opened for merging ({ex.Message}). It will be uploaded as a separate file.");
            return false;
        }
    }

    private static string GetBookmarkTitle(string filename, int index)
    {
        var name = Path.GetFileNameWithoutExtension(filename);

        if (string.IsNullOrWhiteSpace(name))
        {
            name = "Dokument";
        }

        return $"{index}. {name}";
    }
}
