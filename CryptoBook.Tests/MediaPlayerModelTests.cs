using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Models;
using CryptoBook.Services;

using System.IO;
using System.Reflection;
using System.Windows.Media;

using Xunit;

namespace CryptoBook.Tests
{
    public sealed class MediaPlayerModelTests
    {
        [WpfTheory]
        [InlineData(".jpg", true)]
        [InlineData(".mp4", false)]
        public void MtpNavigation_ReleasesPreviousStreamBeforeOpeningNextFile(string extension, bool image)
        {
            var bridge = new WpdStorageProviderTests.BridgeStub();
            string FilePath(string name) => WpdLocatorCodec.Encode("phone", "/Phone/" + name).ToString();
            bridge.Content[("phone", "/Phone/First" + extension)] = [1];
            bridge.Content[("phone", "/Phone/Second" + extension)] = [2];
            var media = new DeviceMediaService(new StorageFacade(
                [new LocalStorageProvider(), new WpdStorageProvider(bridge)]));
            string first = FilePath("First" + extension);
            string second = FilePath("Second" + extension);
            var selection = new MediaCatalogSelection(first,
                [first, FilePath("FIRST" + extension), FilePath(image ? "Other.mp4" : "Other.jpg"), second]);
            var preparation = new SingleStreamPreparation(media);
            using var coordinator = new MediaPlaybackCoordinator();
            using var player = new MediaPlayerModel(
                DispatchProxy.Create<IMediaPlayerService, PlaybackProxy>(),
                DispatchProxy.Create<IImageService, PlaybackProxy>(),
                new WindowContext(new Dictionary<string, object?>()),
                DispatchProxy.Create<IFileOperationCoordinator, PlaybackProxy>(),
                DispatchProxy.Create<IMessageService, PlaybackProxy>(),
                preparation, new ExplorerStub(selection),
                DispatchProxy.Create<IWindowManager, PlaybackProxy>(), coordinator,
                DispatchProxy.Create<IViewRenderSynchronizationService, PlaybackProxy>(), media);

            player.Execute_OpenFile(null);

            Assert.Equal(image, player.IsImageVisible);
            Assert.Equal(!image, player.IsVideoVisible);
            Assert.Equal(!image, Assert.Single(preparation.Streams).CanRead);
            Assert.False(player.CanExecute_DeleteCurrentImage(null));
            Assert.False(player.CanExecute_EditImage(null));
            if(image) player.Execute_NextImage(null);
            else player.Execute_NextVideo(null);

            Assert.Equal([first, second], preparation.Paths);
            Assert.False(preparation.Streams[0].CanRead);
            Assert.Equal(!image, preparation.Streams[1].CanRead);
            Assert.Contains("Second" + extension, player.MediaTitle);
            player.Dispose();
            Assert.False(preparation.Streams[1].CanRead);
        }

        private sealed class ExplorerStub(MediaCatalogSelection selection): IFileExplorerService
        {
            public void Show(string? initialDirectory = null) => throw new NotSupportedException();
            public void ShowFileSelection(string? initialDirectory, Action<MediaCatalogSelection> fileSelected) =>
                fileSelected(selection);
        }

        private sealed class SingleStreamPreparation(DeviceMediaService media): IMediaSourcePreparationService
        {
            public List<Stream> Streams { get; } = [];
            public List<string> Paths { get; } = [];
            public async Task<IPreparedMediaSource> PrepareAsync(string path, CancellationToken cancellationToken = default)
            {
                if(Streams.Any(stream => stream.CanRead)) throw new IOException("Device busy");
                var source = await media.PrepareAsync(StorageLocation.Parse(path), cancellationToken);
                Paths.Add(path);
                Streams.Add(source.PlaybackStream!);
                return source;
            }
        }

        public class PlaybackProxy: DispatchProxy
        {
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
                targetMethod?.Name switch
                {
                    "OpenAsync" or "LoadImageAsync" when args?[0] is Stream { CanRead: true } => Task.CompletedTask,
                    "get_ImageSource" => new DrawingImage(),
                    _ => targetMethod?.ReturnType is { IsValueType: true } type && type != typeof(void)
                        ? Activator.CreateInstance(type) : null
                };
        }

        [Theory]
        [InlineData("photo.jpg", false, true)]
        [InlineData("photo.jpg", true, true)]
        [InlineData("photo.cbook", true, true)]
        [InlineData("photo.cbox", true, true)]
        [InlineData("photo.cbook", false, false)]
        [InlineData("notes.txt", true, false)]
        public void IsImageSequenceCandidate_IncludesSecureContainersOnlyForEncryptedSequence(
            string path,
            bool includeSecureFiles,
            bool expected)
        {
            Assert.Equal(
                expected,
                MediaPlayerModel.IsImageSequenceCandidate(path, includeSecureFiles));
        }

        [Theory]
        [InlineData("clip.mp4", false, true)]
        [InlineData("clip.mkv", false, true)]
        [InlineData("clip.webm", true, true)]
        [InlineData("clip.cbook", true, true)]
        [InlineData("clip.cbox", true, true)]
        [InlineData("clip.cbook", false, false)]
        [InlineData("photo.jpg", true, false)]
        public void IsVideoSequenceCandidate_IncludesSecureContainersOnlyForEncryptedSequence(
            string path,
            bool includeSecureFiles,
            bool expected)
        {
            Assert.Equal(
                expected,
                MediaPlayerModel.IsVideoSequenceCandidate(path, includeSecureFiles));
        }

        [Fact]
        public void BuildSequences_UseFlatCatalogAcrossPhysicalDirectories()
        {
            string root = Path.Combine(Path.GetTempPath(), "CryptoBook.MediaCatalog");
            string selectedImage = Path.Combine(root, "first", "b.jpg");
            string[] catalog =
            [
                Path.Combine(root, "second", "a.png"),
                selectedImage,
                Path.Combine(root, "third", "clip.mp4"),
                Path.Combine(root, "fourth", "notes.txt")
            ];

            IReadOnlyList<string> images = MediaPlayerModel.BuildImageSequence(
                Path.GetFullPath(selectedImage),
                Path.GetDirectoryName(selectedImage),
                includeSecureFiles: false,
                catalog);
            IReadOnlyList<string> videos = MediaPlayerModel.BuildVideoSequence(
                Path.GetFullPath(catalog[2]),
                Path.GetDirectoryName(catalog[2]),
                includeSecureFiles: false,
                catalog);

            Assert.Equal(catalog[..2], images);
            Assert.Equal([catalog[2]], videos);
        }

        [Fact]
        public void BuildImageSequence_EmptyCatalogUsesOriginalSourceDirectory()
        {
            string directory = Path.Combine(
                Path.GetTempPath(),
                $"CryptoBook.MediaSequence.{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            string first = Path.Combine(directory, "first.cbook");
            string selected = Path.Combine(directory, "second.cbook");
            string unrelated = Path.Combine(directory, "notes.txt");

            try
            {
                File.WriteAllBytes(first, [1]);
                File.WriteAllBytes(selected, [2]);
                File.WriteAllBytes(unrelated, [3]);

                IReadOnlyList<string> images =
                    MediaPlayerModel.BuildImageSequence(
                        selected,
                        directory,
                        includeSecureFiles: true,
                        Array.Empty<string>());

                Assert.Equal([first, selected], images);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
