using BenchBook.Core.Projects;

namespace BenchBook.Core.Tests;

/// <summary>The text shown in the sidebar in place of a project's photo: the Mac's cases.</summary>
public class ProjectMonogramTests
{
    [Theory]
    [InlineData("AH-64E", "AH")]
    [InlineData("F-18E Super Hornet", "F18")]
    [InlineData("F-35B", "F35")]
    [InlineData("P-51D Mustang", "P51")]
    [InlineData("Spitfire Mk IX", "SM")]
    [InlineData("Bismarck", "BI")]
    [InlineData("  tiger  ", "TI")]
    [InlineData("1:35 Tiger", "13")]
    [InlineData("", "")]
    public void Monogram(string name, string expected) => Assert.Equal(expected, ProjectMonogram.Text(name));
}
