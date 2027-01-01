namespace BenchBook.Core.Library;

/// <summary>
/// Lays pieces of a printout (a note's blocks, list items) out on pages of a
/// fixed height (#45; the Mac's PrintPagination). A piece goes on the next
/// page when it doesn't fit in what's left of this one; only a piece taller
/// than a whole page is cut, a page at a time.
/// </summary>
public static class PrintPagination
{
    /// <summary>
    /// Where part of a piece goes on a page. Y is where the piece's top goes,
    /// down from the top of the printable area, negative for the rest of a cut
    /// piece. The piece may draw from VisibleTop to VisibleBottom.
    /// </summary>
    public readonly record struct Placement(int Piece, double Y, double VisibleTop, double VisibleBottom);

    /// <summary>A piece's height, and the space to leave above it when something is above it on the same page.</summary>
    public readonly record struct Piece(double Height, double SpaceAbove);

    /// <summary>The pages, each a list of placements, top to bottom. At least one page, even for no pieces.</summary>
    public static List<List<Placement>> Pages(IReadOnlyList<Piece> pieces, double pageHeight, double firstPageTop = 0)
    {
        if (pageHeight <= 0) throw new ArgumentOutOfRangeException(nameof(pageHeight));
        var pages = new List<List<Placement>> { new() };
        var y = Math.Min(firstPageTop, pageHeight);

        void NewPage()
        {
            pages.Add([]);
            y = 0;
        }

        for (var index = 0; index < pieces.Count; index++)
        {
            var height = Math.Max(pieces[index].Height, 0);
            // Nothing above it yet on this page: no space above.
            var top = y == 0 ? 0 : y + pieces[index].SpaceAbove;
            if (top + height > pageHeight && y > 0)
            {
                // Start it on a new page, unless it's too tall for any page
                // and there's a fair amount of room left here.
                var tooTall = height > pageHeight;
                if (!tooTall || pageHeight - top < pageHeight / 4)
                {
                    NewPage();
                    top = 0;
                }
            }
            if (top + height <= pageHeight)
            {
                pages[^1].Add(new Placement(index, top, top, top + height));
                y = top + height;
                continue;
            }
            // Cut it: the first part here, then a page at a time.
            var pieceTop = top;
            while (true)
            {
                pages[^1].Add(new Placement(index, pieceTop, Math.Max(pieceTop, 0), Math.Min(pieceTop + height, pageHeight)));
                if (pieceTop + height <= pageHeight)
                {
                    y = pieceTop + height;
                    break;
                }
                NewPage();
                pieceTop -= pageHeight;
            }
        }
        return pages;
    }
}
