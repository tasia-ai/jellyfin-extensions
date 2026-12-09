using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.Services;
using MediaBrowser.Model.Entities;
using Xunit;

namespace TasiaWebDav.Tests;

public class SingleLibraryModeTests
{
    [Theory]
    [InlineData(true, "Avatar (2009)/Avatar (2009).mkv", "", "Avatar (2009)/Avatar (2009).mkv")]
    [InlineData(true, "Season 01/Episode.mkv", "", "Season 01/Episode.mkv")]
    [InlineData(true, "file.mkv", "", "file.mkv")]
    [InlineData(false, "movies/Avatar/Avatar.mkv", "movies", "Avatar/Avatar.mkv")]
    [InlineData(false, "tv/Series/S01E01.mkv", "tv", "Series/S01E01.mkv")]
    [InlineData(false, "file.mkv", "", "file.mkv")]
    public void ResolveGrouping_GroupsCorrectly(bool singleLibrary, string relativePath, string expectedGroup, string expectedInner)
    {
        var (group, innerPath) = StrmLibraryService.ResolveGrouping(singleLibrary, relativePath);
        Assert.Equal(expectedGroup, group);
        Assert.Equal(expectedInner, innerPath);
    }

    [Theory]
    [InlineData("Gd Movies", "/media/movies", "/media/dav_movies", CollectionTypeOptions.movies)]
    [InlineData("Gd Series", "/media/tv/series", "/media/dav_series", CollectionTypeOptions.tvshows)]
    [InlineData("AM Kids", "/Kids/", "/media/am/kids", CollectionTypeOptions.tvshows)]
    [InlineData("Gd Anime", "/Anime", "/media/am/anime", CollectionTypeOptions.tvshows)]
    [InlineData("Gd Music", "/media/music", "/media/music", CollectionTypeOptions.music)]
    [InlineData("Holiday Photos", "/gallery", null, CollectionTypeOptions.homevideos)]
    [InlineData("Something Else", "/random", "/somewhere", CollectionTypeOptions.mixed)]
    public void GetConnectionCollectionType_DerivesFromConnection(string name, string remotePath, string? libraryFolder, CollectionTypeOptions expected)
    {
        var connection = new WebDavConnection
        {
            Name = name,
            RemotePath = remotePath,
            LibraryFolder = libraryFolder,
            SingleLibrary = true
        };

        Assert.Equal(expected, StrmLibraryService.GetConnectionCollectionType(connection));
        Assert.Equal(expected, StrmLibraryService.GetTargetCollectionType(connection, "ignored-group"));
    }

    [Fact]
    public void GetTargetCollectionType_GroupModeUsesGroupName()
    {
        var connection = new WebDavConnection { Name = "Filmy i Seriale", RemotePath = "/media" };
        Assert.Equal(CollectionTypeOptions.movies, StrmLibraryService.GetTargetCollectionType(connection, "movies"));
        Assert.Equal(CollectionTypeOptions.tvshows, StrmLibraryService.GetTargetCollectionType(connection, "tv"));
        Assert.Equal(CollectionTypeOptions.homevideos, StrmLibraryService.GetTargetCollectionType(connection, "gallery"));
    }

    [Fact]
    public void IsPhotoTarget_SingleLibraryUsesConnectionType()
    {
        var photos = new WebDavConnection { Name = "Holiday Photos", RemotePath = "/gallery", SingleLibrary = true };
        var movies = new WebDavConnection { Name = "Gd Movies", RemotePath = "/media/movies", SingleLibrary = true };

        Assert.True(StrmLibraryService.IsPhotoTarget(photos, string.Empty));
        Assert.False(StrmLibraryService.IsPhotoTarget(movies, string.Empty));
    }
}
