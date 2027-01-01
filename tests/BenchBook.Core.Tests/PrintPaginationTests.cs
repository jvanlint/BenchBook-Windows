using BenchBook.Core.Library;
using Placement = BenchBook.Core.Library.PrintPagination.Placement;

namespace BenchBook.Core.Tests;

/// <summary>Breaking a printed note into pages (#45; the Mac's PrintPaginationTests, #131).</summary>
public class PrintPaginationTests
{
    private static PrintPagination.Piece[] Pieces(params double[] heights) =>
        heights.Select(h => new PrintPagination.Piece(h, 10)).ToArray();

    [Fact]
    public void PutsPiecesOneBelowAnother() =>
        Assert.Equal([[new Placement(0, 0, 0, 20), new Placement(1, 30, 30, 60)]], PrintPagination.Pages(Pieces(20, 30), 100));

    [Fact]
    public void StartsBelowTheHeading() =>
        Assert.Equal([[new Placement(0, 50, 50, 70)]], PrintPagination.Pages(Pieces(20), 100, firstPageTop: 40));

    [Fact]
    public void MovesAPieceThatDoesntFitToTheNextPage() =>
        // No space above at the top of a page.
        Assert.Equal([[new Placement(0, 0, 0, 60)], [new Placement(1, 0, 0, 35)]], PrintPagination.Pages(Pieces(60, 35), 100));

    [Fact]
    public void CutsAPieceTallerThanAPage() =>
        // Plenty of room left on the first page, so it starts there.
        Assert.Equal(
            [
                [new Placement(0, 0, 0, 20), new Placement(1, 30, 30, 100)],
                [new Placement(1, -70, 0, 100)],
                [new Placement(1, -170, 0, 80)],
            ],
            PrintPagination.Pages(Pieces(20, 250), 100));

    [Fact]
    public void StartsATallPieceOnANewPageWhenLittleIsLeft() =>
        Assert.Equal(
            [
                [new Placement(0, 0, 0, 80)],
                [new Placement(1, 0, 0, 100)],
                [new Placement(1, -100, 0, 50)],
            ],
            PrintPagination.Pages(Pieces(80, 150), 100));

    [Fact]
    public void HasAPageForAnEmptyNote() =>
        Assert.Equal([[]], PrintPagination.Pages([], 100));
}
