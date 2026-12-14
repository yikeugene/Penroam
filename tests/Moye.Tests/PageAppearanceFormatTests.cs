using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Ink;
using System.Windows.Input;
using Microsoft.Data.Sqlite;
using Moye.Models;
using Moye.Services;

namespace Moye.Tests;

/// <summary>Format 6: paper color, spacing and rotation; object rotation, crop, lock and groups.</summary>
public sealed class PageAppearanceFormatTests
{
    [Fact]
    public async Task DatabaseAndBackupPreserveFormatSixFields()
    {
        using var directory = new StorageTestDirectory();
        using var repository = new SqliteNotebookRepository(directory.DatabasePath);
        var asset = await repository.PutAssetAsync("photo.png", "image/png", [4, 5, 6]);
        var document = new NotebookDocument { Pages = [CreatePage(asset.Id)] };
        await repository.SaveAsync(document);

        var loaded = (await repository.LoadAsync(document.Id))!;
        AssertFormatSixFields(loaded.Pages[0], asset.Id);
        using (var connection = Open(directory.DatabasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA user_version";
            Assert.Equal(6L, command.ExecuteScalar());
        }

        var service = new BackupService(repository);
        var path = Path.Combine(directory.Root, "format-six.moye");
        await service.ExportAsync(path, [document]);
        using (var archive = ZipFile.OpenRead(path))
        {
            using var stream = archive.GetEntry("manifest.json")!.Open();
            Assert.Equal(6, JsonNode.Parse(stream)!["version"]!.GetValue<int>());
        }
        var restored = Assert.Single(await service.ImportAsync(path));
        AssertFormatSixFields(restored.Pages[0], asset.Id);
        Assert.NotEqual(document.Pages[0].Images[0].Id, restored.Pages[0].Images[0].Id);
    }

    [Fact]
    public void SnapshotsCopyEveryFormatSixField()
    {
        var page = CreatePage(new string('b', 64));
        var copy = page.Snapshot();
        AssertFormatSixFields(copy, new string('b', 64));
        copy.Images[0].Locked = false;
        copy.Texts[0].Rotation = 0;
        Assert.True(page.Images[0].Locked);
        Assert.Equal(30, page.Texts[0].Rotation);
    }

    [Fact]
    public async Task LegacyPagesLoadAsWhiteUprightWholeObjects()
    {
        using var directory = new StorageTestDirectory();
        using var repository = new SqliteNotebookRepository(directory.DatabasePath);
        var asset = await repository.PutAssetAsync("photo.png", "image/png", [4]);
        var document = new NotebookDocument { Pages = [new NotePage { Texts = [new NoteText { Text = "old" }], Images = [new NoteImage { AssetId = asset.Id }] }] };
        await repository.SaveAsync(document);
        using (var connection = Open(directory.DatabasePath))
        using (var command = connection.CreateCommand())
        {
            // Remove the format 6 fields exactly as a format 5 writer would have stored the page.
            command.CommandText = """
                UPDATE pages SET metadata_json=json_remove(metadata_json,'$.paperColor','$.paperSpacing','$.paperRotation',
                  '$.texts[0].rotation','$.texts[0].groupId','$.images[0].rotation','$.images[0].cropX','$.images[0].cropY',
                  '$.images[0].cropWidth','$.images[0].cropHeight','$.images[0].locked','$.images[0].groupId'),content_hash='';
                PRAGMA user_version=5;
                """;
            command.ExecuteNonQuery();
        }
        using var reopened = new SqliteNotebookRepository(directory.DatabasePath);
        var page = (await reopened.LoadAsync(document.Id))!.Pages[0];
        Assert.Null(page.PaperColor);
        Assert.Equal(0, page.PaperSpacing);
        Assert.Equal(0, page.PaperRotation);
        Assert.Equal(0, page.Texts[0].Rotation);
        Assert.Null(page.Texts[0].GroupId);
        var image = page.Images[0];
        Assert.Equal((0d, 0d, 1d, 1d), (image.CropX, image.CropY, image.CropWidth, image.CropHeight));
        Assert.False(image.Locked);
        Assert.False(PageAppearance.IsCropped(image));
        using var check = Open(directory.DatabasePath);
        using var version = check.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        Assert.Equal(6L, version.ExecuteScalar());
    }

    [Theory]
    [InlineData("paperRotation", 45)]
    [InlineData("paperSpacing", 2)]
    [InlineData("paperColor", "#12345")]
    [InlineData("cropWidth", 0)]
    [InlineData("cropX", .9)]
    [InlineData("rotation", 400)]
    [InlineData("groupId", "bad id!")]
    [InlineData("missing", "paperColor")]
    [InlineData("missing", "locked")]
    public async Task InvalidOrIncompleteFormatSixBackupsAreRejected(string field, object value)
    {
        using var sourceDirectory = new StorageTestDirectory();
        using var destinationDirectory = new StorageTestDirectory();
        using var source = new SqliteNotebookRepository(sourceDirectory.DatabasePath);
        using var destination = new SqliteNotebookRepository(destinationDirectory.DatabasePath);
        var asset = await source.PutAssetAsync("photo.png", "image/png", [9]);
        var document = new NotebookDocument { Pages = [CreatePage(asset.Id)] };
        var path = Path.Combine(sourceDirectory.Root, "damaged.moye");
        await new BackupService(source).ExportAsync(path, [document]);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            JsonNode notebook;
            using (var stream = archive.GetEntry("notebooks/000000.json")!.Open()) notebook = JsonNode.Parse(stream)!;
            var page = notebook["pages"]![0]!.AsObject();
            var image = page["images"]![0]!.AsObject();
            switch (field)
            {
                case "missing" when (string)value == "paperColor": page.Remove("paperColor"); break;
                case "missing": image.Remove((string)value); break;
                case "paperRotation" or "paperSpacing" or "paperColor": page[field] = JsonValue.Create(value); break;
                default: image[field] = JsonValue.Create(value); break;
            }
            var json = notebook.ToJsonString();
            archive.GetEntry("notebooks/000000.json")!.Delete();
            using (var writer = new StreamWriter(archive.CreateEntry("notebooks/000000.json").Open(), new UTF8Encoding(false))) writer.Write(json);
            JsonNode manifest;
            using (var stream = archive.GetEntry("manifest.json")!.Open()) manifest = JsonNode.Parse(stream)!;
            manifest["notebooks"]![0]!["sha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
            archive.GetEntry("manifest.json")!.Delete();
            using var manifestWriter = new StreamWriter(archive.CreateEntry("manifest.json").Open(), new UTF8Encoding(false));
            manifestWriter.Write(manifest.ToJsonString());
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => new BackupService(destination).ImportAsync(path));
        Assert.Empty(await destination.ListAsync());
    }

    [Theory]
    [InlineData(-90, 270)]
    [InlineData(450, 90)]
    [InlineData(359.99999999999, 0)]
    [InlineData(double.NaN, 0)]
    public void RotationsNormalizeIntoOneTurn(double degrees, double expected)
        => Assert.Equal(expected, PageAppearance.NormalizeRotation(degrees), 6);

    [Fact]
    public void DarkPaperIsDetectedFromLuminance()
    {
        Assert.True(PageAppearance.IsDark(PageAppearance.ParsePaperColor("#1E2125")));
        Assert.True(PageAppearance.IsDark(PageAppearance.ParsePaperColor("#3A4148")));
        Assert.False(PageAppearance.IsDark(PageAppearance.ParsePaperColor("#FBF6E9")));
        Assert.False(PageAppearance.IsDark(PageAppearance.ParsePaperColor(null)));
        Assert.False(PageAppearance.IsDark(PageAppearance.ParsePaperColor("not a color")));
    }

    private static NotePage CreatePage(string assetId)
    {
        var strokes = new StrokeCollection { new Stroke(new StylusPointCollection { new StylusPoint(10, 10), new StylusPoint(40, 50) }) };
        InkGroups.Set(strokes[0], "group-a");
        using var ink = new MemoryStream();
        strokes.Save(ink);
        return new NotePage
        {
            PaperColor = "#1E2125", PaperSpacing = 28, PaperRotation = 90, InkData = ink.ToArray(),
            Texts = [new NoteText { Text = "turned", Rotation = 30, GroupId = "group-a" }],
            Images = [new NoteImage { AssetId = assetId, Rotation = 270, CropX = .1, CropY = .2, CropWidth = .5, CropHeight = .6, Locked = true, GroupId = "group-a" }]
        };
    }

    private static void AssertFormatSixFields(NotePage page, string assetId)
    {
        Assert.Equal("#1E2125", page.PaperColor);
        Assert.Equal(28, page.PaperSpacing);
        Assert.Equal(90, page.PaperRotation);
        Assert.Equal(30, page.Texts[0].Rotation);
        Assert.Equal("group-a", page.Texts[0].GroupId);
        var image = page.Images[0];
        Assert.Equal(assetId, image.AssetId);
        Assert.Equal(270, image.Rotation);
        Assert.Equal((.1, .2, .5, .6), (image.CropX, image.CropY, image.CropWidth, image.CropHeight));
        Assert.True(image.Locked);
        Assert.Equal("group-a", image.GroupId);
        var strokes = new StrokeCollection(new MemoryStream(page.InkData, false));
        Assert.Equal("group-a", InkGroups.Get(strokes[0]));
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
}
