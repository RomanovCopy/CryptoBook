using CryptoBook.Interfaces;
using CryptoBook.Services;

using CryptoBook.Infrastructure;

using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace CryptoBook.Security
{
    /// <summary>
    /// Потоковый кодек защищённого формата V2. Шифрует данные независимыми
    /// аутентифицированными блоками, чтобы не загружать исходный файл целиком в память.
    /// </summary>
    public sealed class SecureFileV2Codec: ISecureFileV2Codec
    {
        private const byte FormatVersion = 2;
        private const byte Argon2idAlgorithm = 1;
        private const byte Aes256GcmAlgorithm = 1;
        private const byte FinalChunkFlag = 1;
        private const int HeaderSize = 66;
        private const int RecordHeaderSize = 5;

        private readonly IKeyProvider _keyProvider;
        private readonly SecureFileV2Options _options;
        private readonly SemaphoreSlim _commitGate = new(1, 1);

        public SecureFileV2Codec(
            IKeyProvider keyProvider,
            SecureFileV2Options options)
        {
            _keyProvider = keyProvider ?? throw new ArgumentNullException(nameof(keyProvider));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _options.Validate();
        }

        public async Task<bool> HasHeaderAsync(
            string filePath,
            CancellationToken cancellationToken = default)
        {
            await using FileStream stream = OpenRead(filePath);
            if(stream.Length < SecureFileFormat.V2MagicHeader.Length)
                return false;

            byte[] header = new byte[SecureFileFormat.V2MagicHeader.Length];
            await stream.ReadExactlyAsync(header, cancellationToken);
            return header.AsSpan().SequenceEqual(SecureFileFormat.V2MagicHeader);
        }

        public async Task EncryptFileAsync(
            string inputFile,
            string outputFile,
            IProgressReporter? progress = null,
            CancellationToken cancellationToken = default)
        {
            StagedEncryption staged;
            await using(FileStream input = OpenRead(inputFile))
            {
                staged = await EncryptToTemporaryFileAsync(
                    input,
                    Path.GetExtension(inputFile),
                    outputFile,
                    progress,
                    cancellationToken);
            }

            await CommitEncryptedFileAsync(
                staged,
                Path.GetExtension(inputFile),
                cancellationToken);
        }

        public async Task EncryptStreamAsync(
            Stream input,
            string originalExtension,
            string outputFile,
            IProgressReporter? progress = null,
            CancellationToken cancellationToken = default)
        {
            StagedEncryption staged = await EncryptToTemporaryFileAsync(
                input,
                originalExtension,
                outputFile,
                progress,
                cancellationToken);

            await CommitEncryptedFileAsync(staged, originalExtension, cancellationToken);
        }

        private static async Task<bool> DestinationIsEncryptedAsync(
            string outputFile,
            CancellationToken cancellationToken)
        {
            if(!File.Exists(outputFile))
                return false;

            await using FileStream stream = OpenRead(outputFile);
            int requiredLength = Math.Max(
                SecureFileFormat.MagicHeader.Length,
                SecureFileFormat.V2MagicHeader.Length);
            byte[] header = new byte[requiredLength];
            int bytesRead = 0;
            while(bytesRead < header.Length)
            {
                int read = await stream.ReadAsync(
                    header.AsMemory(bytesRead),
                    cancellationToken);
                if(read == 0)
                    break;
                bytesRead += read;
            }

            // Do not create a new backup with the cheaper, legacy password verifier.
            return HasPrefix(
                       header,
                       bytesRead,
                       SecureFileFormat.V2MagicHeader);
        }

        private static bool HasPrefix(
            byte[] content,
            int contentLength,
            byte[] expected) =>
            contentLength >= expected.Length &&
            content.AsSpan(0, expected.Length).SequenceEqual(expected);

        private async Task<StagedEncryption> EncryptToTemporaryFileAsync(
            Stream input,
            string originalExtension,
            string outputFile,
            IProgressReporter? progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(input);
            if(!_keyProvider.CanEncrypt)
                throw new CryptographicException(LocalizationManager.GetString("Key.StrongPasswordRequired"));
            if(!input.CanRead || !input.CanSeek)
                throw new ArgumentException(
                    "Поток должен поддерживать чтение и позиционирование.",
                    nameof(input));
            ArgumentException.ThrowIfNullOrWhiteSpace(originalExtension);

            // Сначала формируем контейнер рядом с целевым файлом: это позволяет
            // завершить операцию атомарной заменой и не оставить частичный результат.
            string fullOutputPath = Path.GetFullPath(outputFile);
            string outputDirectory = Path.GetDirectoryName(fullOutputPath) ??
                throw new IOException("Не удалось определить каталог назначения.");
            string tempFile = Path.Combine(
                outputDirectory,
                $".{Path.GetFileName(outputFile)}.{Guid.NewGuid():N}.tmp");

            try
            {
                await EncryptCoreAsync(
                    input,
                    originalExtension,
                    tempFile,
                    progress,
                    cancellationToken);
                return new StagedEncryption(tempFile, fullOutputPath);
            } catch
            {
                TryDelete(tempFile);
                throw;
            }
        }

        private async Task CommitEncryptedFileAsync(
            StagedEncryption staged,
            string originalExtension,
            CancellationToken cancellationToken)
        {
            try
            {
                await _commitGate.WaitAsync(cancellationToken);
                try
                {
                    bool preserveBackup = await DestinationIsEncryptedAsync(
                        staged.OutputPath, cancellationToken);
                    await ProtectExistingBackupAsync(staged.OutputPath + ".bak",
                        originalExtension, cancellationToken);

                    // Only an existing V2 container can become a new backup.
                    if(preserveBackup)
                        AtomicFileCommit.CommitWithBackup(staged.TemporaryPath, staged.OutputPath);
                    else
                        AtomicFileCommit.CommitWithoutBackup(staged.TemporaryPath, staged.OutputPath);
                }
                finally { _commitGate.Release(); }
            }
            catch
            {
                TryDelete(staged.TemporaryPath);
                throw;
            }
        }

        private async Task ProtectExistingBackupAsync(
            string backupPath,
            string originalExtension,
            CancellationToken cancellationToken)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(backupPath); }
            catch(FileNotFoundException) { return; }
            if((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException(LocalizationManager.GetString("Security.InvalidBackupFile"));

            StagedEncryption protectedBackup;
            await using(FileStream backup = OpenRead(backupPath))
            {
                var header = new byte[Math.Max(SecureFileFormat.MagicHeader.Length,
                    SecureFileFormat.V2MagicHeader.Length)];
                int length = await backup.ReadAtLeastAsync(header, header.Length, false, cancellationToken);
                if(HasPrefix(header, length, SecureFileFormat.MagicHeader) ||
                   HasPrefix(header, length, SecureFileFormat.V2MagicHeader))
                    return;

                backup.Position = 0;
                protectedBackup = await EncryptToTemporaryFileAsync(backup,
                    originalExtension, backupPath, progress: null, cancellationToken);
            }

            // Protect the sidecar before publishing the replacement document.
            try { AtomicFileCommit.CommitWithoutBackup(protectedBackup.TemporaryPath, backupPath); }
            finally { TryDelete(protectedBackup.TemporaryPath); }
        }

        public async Task DecryptFileAsyncToFile(
            string inputFile,
            string outputFile,
            IProgressReporter? progress = null,
            CancellationToken cancellationToken = default)
        {
            string? finalFile = null;
            string? tempFile = null;

            try
            {
                await DecryptCoreAsync(
                    inputFile,
                    extension =>
                    {
                        finalFile = outputFile + extension;
                        tempFile = finalFile + $".{Guid.NewGuid():N}.tmp";
                        return new FileStream(
                            tempFile,
                            FileMode.CreateNew,
                            FileAccess.Write,
                            FileShare.None,
                            SecureFileFormat.BufferSize,
                            FileOptions.Asynchronous | FileOptions.SequentialScan);
                    },
                    leaveOutputOpen: false,
                    progress,
                    cancellationToken);

                AtomicFileCommit.CommitWithoutBackup(tempFile!, finalFile!);
            } catch
            {
                if(tempFile is not null)
                    TryDelete(tempFile);
                throw;
            }
        }

        public async Task<Stream> DecryptFileAsyncToStream(
            string inputFile,
            IProgressReporter? progress = null,
            CancellationToken cancellationToken = default)
        {
            DecryptedFileContent decrypted = await DecryptFileContentAsync(
                inputFile,
                progress,
                cancellationToken);
            return decrypted.Content;
        }

        public async Task<DecryptedFileContent> DecryptFileContentAsync(
            string inputFile,
            IProgressReporter? progress = null,
            CancellationToken cancellationToken = default)
        {
            SensitiveMemoryStream output = new();
            try
            {
                string extension = await DecryptCoreAsync(
                    inputFile,
                    _ => output,
                    leaveOutputOpen: true,
                    progress,
                    cancellationToken);
                output.Position = 0;
                return new DecryptedFileContent(output, extension);
            } catch
            {
                await output.DisposeAsync();
                throw;
            }
        }

        public async Task<DecryptedFileContent> OpenDecryptedReadStreamAsync(
            string inputFile,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(inputFile);

            FileStream? input = null;
            byte[]? key = null;
            try
            {
                input = OpenRandomRead(inputFile);
                byte[] header = new byte[HeaderSize];
                await input.ReadExactlyAsync(header, cancellationToken);
                ParsedHeader parsed = ParseHeader(header);
                ValidatePhysicalLength(input.Length, parsed);

                key = await _keyProvider.DeriveKeyAsync(
                    parsed.Salt,
                    parsed.Parameters,
                    cancellationToken);

                var stream = new SeekableV2DecryptionStream(
                    input,
                    header,
                    parsed,
                    key);
                input = null;
                key = null;
                return new DecryptedFileContent(
                    stream,
                    stream.OriginalExtension);
            }
            finally
            {
                if(key is not null)
                    CryptographicOperations.ZeroMemory(key);
                if(input is not null)
                    await input.DisposeAsync();
            }
        }

        private async Task EncryptCoreAsync(
            Stream input,
            string originalExtension,
            string tempFile,
            IProgressReporter? progress,
            CancellationToken cancellationToken)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(SecureFileFormat.SaltSize);
            byte[] baseNonce = RandomNumberGenerator.GetBytes(SecureFileFormat.NonceSize);
            // Последние восемь байтов зарезервированы под номер блока. Благодаря этому
            // каждый блок получает уникальный nonce при одном случайном префиксе.
            baseNonce.AsSpan(4).Clear();

            KeyDerivationParameters parameters = _options.KeyDerivation;
            byte[]? key = null;
            byte[] plaintext = new byte[_options.ChunkSize];
            byte[] ciphertext = new byte[_options.ChunkSize];
            byte[] tag = new byte[SecureFileFormat.GcmTagSize];
            byte[] nonce = new byte[SecureFileFormat.NonceSize];

            try
            {
                key = await _keyProvider.DeriveEncryptionKeyAsync(
                    salt,
                    parameters,
                    cancellationToken);

                if(!originalExtension.StartsWith('.') ||
                   originalExtension.IndexOfAny(
                       Path.GetInvalidFileNameChars()) >= 0)
                {
                    throw new CryptographicException(
                        LocalizationManager.GetString(
                            "Security.InvalidExtension"));
                }

                byte[] extension =
                    Encoding.UTF8.GetBytes(originalExtension);
                if(extension.Length is <= 0 or
                   > SecureFileFormat.MaxExtensionLength)
                    throw new CryptographicException("Некорректная длина расширения файла.");

                // Расширение входит в зашифрованную полезную нагрузку и не раскрывает
                // исходный тип файла по незашифрованному заголовку контейнера.
                byte[] metadata = new byte[sizeof(int) + extension.Length];
                BinaryPrimitives.WriteInt32LittleEndian(metadata, extension.Length);
                extension.CopyTo(metadata.AsSpan(sizeof(int)));

                long contentLength = input.Length - input.Position;
                long payloadLength =
                    checked(contentLength + metadata.Length);
                byte[] header = CreateHeader(
                    parameters,
                    salt,
                    baseNonce,
                    payloadLength,
                    _options.ChunkSize);

                await using FileStream output = new(
                    tempFile,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    SecureFileFormat.BufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await output.WriteAsync(header, cancellationToken);

                using AesGcm aes = new(key, SecureFileFormat.GcmTagSize);
                long remaining = payloadLength;
                long fileProcessed = 0;
                ulong chunkIndex = 0;
                bool firstChunk = true;

                while(remaining > 0)
                {
                    int chunkLength = (int)Math.Min(plaintext.Length, remaining);
                    int offset = 0;

                    // Метаданные занимают начало первого блока, далее без разрывов
                    // следуют байты исходного файла.
                    if(firstChunk)
                    {
                        metadata.CopyTo(plaintext, 0);
                        offset = metadata.Length;
                        firstChunk = false;
                    }

                    int fileBytes = await ReadUpToAsync(
                        input,
                        plaintext.AsMemory(offset, chunkLength - offset),
                        cancellationToken);
                    int actualLength = offset + fileBytes;
                    if(actualLength != chunkLength)
                        throw new EndOfStreamException("Исходный файл неожиданно закончился.");

                    remaining -= actualLength;
                    byte flags = remaining == 0 ? FinalChunkFlag : (byte)0;
                    byte[] recordHeader = new byte[RecordHeaderSize];
                    recordHeader[0] = flags;
                    BinaryPrimitives.WriteInt32LittleEndian(recordHeader.AsSpan(1), actualLength);

                    CreateNonce(baseNonce, chunkIndex, nonce);
                    // Заголовок контейнера, номер и длина блока аутентифицируются как AAD:
                    // их подмена должна обнаруживаться даже при неизменном шифротексте.
                    byte[] associatedData = CreateAssociatedData(header, chunkIndex, recordHeader);
                    aes.Encrypt(
                        nonce,
                        plaintext.AsSpan(0, actualLength),
                        ciphertext.AsSpan(0, actualLength),
                        tag,
                        associatedData);

                    await output.WriteAsync(recordHeader, cancellationToken);
                    await output.WriteAsync(ciphertext.AsMemory(0, actualLength), cancellationToken);
                    await output.WriteAsync(tag, cancellationToken);

                    fileProcessed += fileBytes;
                    if(contentLength > 0)
                        progress?.Report(
                            (double)fileProcessed / contentLength);
                    chunkIndex++;
                }

                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
                progress?.Report(1.0);
            } finally
            {
                // Ключ и буферы открытого текста не должны оставаться в управляемой памяти
                // дольше, чем требуется для операции.
                if(key is not null)
                    CryptographicOperations.ZeroMemory(key);
                CryptographicOperations.ZeroMemory(plaintext);
                CryptographicOperations.ZeroMemory(nonce);
            }
        }

        private async Task<string> DecryptCoreAsync(
            string inputFile,
            Func<string, Stream> outputFactory,
            bool leaveOutputOpen,
            IProgressReporter? progress,
            CancellationToken cancellationToken)
        {
            byte[]? key = null;
            Stream? output = null;
            byte[] plaintext = new byte[SecureFileFormat.V2ChunkSize];
            byte[] ciphertext = new byte[SecureFileFormat.V2ChunkSize];
            byte[] tag = new byte[SecureFileFormat.GcmTagSize];
            byte[] nonce = new byte[SecureFileFormat.NonceSize];
            string? originalExtension = null;

            try
            {
                await using FileStream input = OpenRead(inputFile);
                byte[] header = new byte[HeaderSize];
                await input.ReadExactlyAsync(header, cancellationToken);
                ParsedHeader parsed = ParseHeader(header);

                key = await _keyProvider.DeriveKeyAsync(
                    parsed.Salt,
                    parsed.Parameters,
                    cancellationToken);

                using AesGcm aes = new(key, SecureFileFormat.GcmTagSize);
                long remaining = parsed.PayloadLength;
                ulong chunkIndex = 0;
                bool finalSeen = false;
                bool firstChunk = true;
                long contentProcessed = 0;
                long contentLength = 0;

                while(remaining > 0)
                {
                    byte[] recordHeader = new byte[RecordHeaderSize];
                    await input.ReadExactlyAsync(recordHeader, cancellationToken);
                    byte flags = recordHeader[0];
                    int chunkLength = BinaryPrimitives.ReadInt32LittleEndian(recordHeader.AsSpan(1));

                    if((flags & ~FinalChunkFlag) != 0 ||
                       chunkLength <= 0 ||
                       chunkLength > parsed.ChunkSize ||
                       chunkLength > remaining)
                    {
                        throw new CryptographicException("Некорректная структура блока.");
                    }

                    await input.ReadExactlyAsync(ciphertext.AsMemory(0, chunkLength), cancellationToken);
                    await input.ReadExactlyAsync(tag, cancellationToken);

                    CreateNonce(parsed.BaseNonce, chunkIndex, nonce);
                    byte[] associatedData = CreateAssociatedData(header, chunkIndex, recordHeader);
                    aes.Decrypt(
                        nonce,
                        ciphertext.AsSpan(0, chunkLength),
                        tag,
                        plaintext.AsSpan(0, chunkLength),
                        associatedData);

                    int dataOffset = 0;
                    if(firstChunk)
                    {
                        if(chunkLength < sizeof(int))
                            throw new CryptographicException("Отсутствуют метаданные файла.");

                        int extensionLength = BinaryPrimitives.ReadInt32LittleEndian(plaintext);
                        if(extensionLength is <= 0 or > SecureFileFormat.MaxExtensionLength ||
                           sizeof(int) + extensionLength > chunkLength)
                        {
                            throw new CryptographicException(
                                LocalizationManager.GetString(
                                    "Security.InvalidExtension"));
                        }

                        string extension = Encoding.UTF8.GetString(
                            plaintext,
                            sizeof(int),
                            extensionLength);
                        if(!extension.StartsWith('.') ||
                           extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        {
                            throw new CryptographicException(
                                LocalizationManager.GetString(
                                    "Security.InvalidExtension"));
                        }

                        output = outputFactory(extension);
                        originalExtension = extension;
                        dataOffset = sizeof(int) + extensionLength;
                        contentLength = parsed.PayloadLength - dataOffset;
                        firstChunk = false;
                    }

                    if(output is null)
                        throw new CryptographicException("Не удалось создать выходной поток.");

                    int dataLength = chunkLength - dataOffset;
                    if(dataLength > 0)
                        await output.WriteAsync(plaintext.AsMemory(dataOffset, dataLength), cancellationToken);

                    remaining -= chunkLength;
                    contentProcessed += dataLength;
                    finalSeen = (flags & FinalChunkFlag) != 0;
                    if(finalSeen != (remaining == 0))
                        throw new CryptographicException("Некорректный завершающий блок.");

                    if(contentLength > 0)
                        progress?.Report(Math.Min(1.0, (double)contentProcessed / contentLength));
                    chunkIndex++;
                }

                if(!finalSeen || input.Position != input.Length)
                    throw new CryptographicException("Некорректное завершение защищённого файла.");

                if(output is not null)
                    await output.FlushAsync(cancellationToken);
                progress?.Report(1.0);
                return originalExtension ?? throw new CryptographicException(
                    LocalizationManager.GetString(
                        "Security.InvalidExtension"));
            } finally
            {
                if(key is not null)
                    CryptographicOperations.ZeroMemory(key);
                CryptographicOperations.ZeroMemory(plaintext);
                CryptographicOperations.ZeroMemory(nonce);

                if(output is not null && !leaveOutputOpen)
                    await output.DisposeAsync();
            }
        }

        private static byte[] CreateHeader(
            KeyDerivationParameters parameters,
            byte[] salt,
            byte[] baseNonce,
            long payloadLength,
            int chunkSize)
        {
            byte[] header = new byte[HeaderSize];
            SecureFileFormat.V2MagicHeader.CopyTo(header, 0);
            header[8] = FormatVersion;
            header[9] = Argon2idAlgorithm;
            header[10] = Aes256GcmAlgorithm;
            header[11] = SecureFileFormat.SaltSize;
            header[12] = SecureFileFormat.NonceSize;
            header[13] = SecureFileFormat.GcmTagSize;
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(14), parameters.Iterations);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(18), parameters.MemorySizeKiB);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(22), parameters.DegreeOfParallelism);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(26), chunkSize);
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(30), payloadLength);
            salt.CopyTo(header, 38);
            baseNonce.CopyTo(header, 54);
            return header;
        }

        private static ParsedHeader ParseHeader(byte[] header)
        {
            // Все поля заголовка считаются недоверенными: до выделения буферов и
            // запуска Argon2id проверяем версию, алгоритмы и допустимые границы.
            if(header.Length != HeaderSize ||
               !header.AsSpan(0, SecureFileFormat.V2MagicHeader.Length)
                   .SequenceEqual(SecureFileFormat.V2MagicHeader) ||
               header[8] != FormatVersion ||
               header[9] != Argon2idAlgorithm ||
               header[10] != Aes256GcmAlgorithm ||
               header[11] != SecureFileFormat.SaltSize ||
               header[12] != SecureFileFormat.NonceSize ||
               header[13] != SecureFileFormat.GcmTagSize)
            {
                throw new CryptographicException("Неподдерживаемый формат защищённого файла.");
            }

            KeyDerivationParameters parameters = new(
                BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(14)),
                BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(18)),
                BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(22)),
                32);
            parameters.Validate();

            int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(26));
            long payloadLength = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(30));
            if(chunkSize is < 4096 or > SecureFileFormat.V2ChunkSize ||
               payloadLength is <= sizeof(int) or > long.MaxValue - HeaderSize)
            {
                throw new CryptographicException("Недопустимые параметры защищённого файла.");
            }

            return new ParsedHeader(
                parameters,
                header.AsSpan(38, SecureFileFormat.SaltSize).ToArray(),
                header.AsSpan(54, SecureFileFormat.NonceSize).ToArray(),
                chunkSize,
                payloadLength);
        }

        private static byte[] CreateAssociatedData(
            byte[] header,
            ulong chunkIndex,
            ReadOnlySpan<byte> recordHeader)
        {
            byte[] associatedData = new byte[header.Length + sizeof(ulong) + RecordHeaderSize];
            header.CopyTo(associatedData, 0);
            BinaryPrimitives.WriteUInt64LittleEndian(
                associatedData.AsSpan(header.Length),
                chunkIndex);
            recordHeader.CopyTo(associatedData.AsSpan(header.Length + sizeof(ulong)));
            return associatedData;
        }

        private static void CreateNonce(byte[] baseNonce, ulong chunkIndex, byte[] destination)
        {
            baseNonce.CopyTo(destination, 0);
            // Сетевой порядок байтов даёт однозначное представление счётчика
            // и не зависит от архитектуры машины.
            BinaryPrimitives.WriteUInt64BigEndian(destination.AsSpan(4), chunkIndex);
        }

        private static async Task<int> ReadUpToAsync(
            Stream stream,
            Memory<byte> destination,
            CancellationToken cancellationToken)
        {
            int total = 0;
            while(total < destination.Length)
            {
                int read = await stream.ReadAsync(destination[total..], cancellationToken);
                if(read == 0)
                    break;
                total += read;
            }
            return total;
        }

        private static FileStream OpenRead(string path) =>
            SharedFileReadStream.Open(path, SecureFileFormat.BufferSize);

        private static FileStream OpenRandomRead(string path) =>
            new(
                path,
                FileMode.Open,
                FileAccess.Read,
                SharedFileReadStream.ShareMode,
                SecureFileFormat.BufferSize,
                FileOptions.Asynchronous | FileOptions.RandomAccess);

        private static void ValidatePhysicalLength(
            long physicalLength,
            ParsedHeader parsed)
        {
            long recordCount =
                ((parsed.PayloadLength - 1) / parsed.ChunkSize) + 1;
            const int recordOverhead = RecordHeaderSize +
                SecureFileFormat.GcmTagSize;
            if(recordCount >
               (long.MaxValue - HeaderSize - parsed.PayloadLength) /
               recordOverhead)
            {
                throw new CryptographicException(
                    "Недопустимая длина защищённого файла.");
            }

            long expectedLength = HeaderSize + parsed.PayloadLength +
                recordCount * recordOverhead;
            if(physicalLength != expectedLength)
                throw new IOException("Некорректная длина защищённого файла.");
        }

        private static void TryDelete(string path)
        {
            try
            {
                if(File.Exists(path))
                    File.Delete(path);
            } catch
            {
            }
        }

        private sealed class SeekableV2DecryptionStream: Stream
        {
            private readonly object syncRoot = new();
            private readonly FileStream input;
            private readonly ParsedHeader parsed;
            private readonly byte[] key;
            private readonly AesGcm aes;
            private readonly byte[] plaintext;
            private readonly byte[] ciphertext;
            private readonly byte[] recordHeader = new byte[RecordHeaderSize];
            private readonly byte[] tag = new byte[SecureFileFormat.GcmTagSize];
            private readonly byte[] nonce = new byte[SecureFileFormat.NonceSize];
            private readonly byte[] associatedData;
            private readonly long chunkCount;
            private readonly int contentOffset;
            private readonly long contentLength;
            private long cachedChunkIndex = -1;
            private int cachedChunkLength;
            private long position;
            private bool disposed;

            public SeekableV2DecryptionStream(
                FileStream input,
                byte[] header,
                ParsedHeader parsed,
                byte[] key)
            {
                this.input = input;
                this.parsed = parsed;
                this.key = key;
                aes = new AesGcm(key, SecureFileFormat.GcmTagSize);
                plaintext = new byte[parsed.ChunkSize];
                ciphertext = new byte[parsed.ChunkSize];
                associatedData = new byte[
                    HeaderSize + sizeof(ulong) + RecordHeaderSize];
                header.CopyTo(associatedData, 0);
                chunkCount = ((parsed.PayloadLength - 1) /
                    parsed.ChunkSize) + 1;

                try
                {
                    LoadChunk(0);
                    if(cachedChunkLength < sizeof(int))
                        throw new CryptographicException(
                            "Отсутствуют метаданные файла.");

                    int extensionLength =
                        BinaryPrimitives.ReadInt32LittleEndian(plaintext);
                    if(extensionLength is <= 0 or >
                           SecureFileFormat.MaxExtensionLength ||
                       sizeof(int) + extensionLength > cachedChunkLength)
                    {
                        throw new CryptographicException(
                            LocalizationManager.GetString(
                                "Security.InvalidExtension"));
                    }

                    OriginalExtension = Encoding.UTF8.GetString(
                        plaintext,
                        sizeof(int),
                        extensionLength);
                    if(!OriginalExtension.StartsWith('.') ||
                       OriginalExtension.IndexOfAny(
                           Path.GetInvalidFileNameChars()) >= 0)
                    {
                        throw new CryptographicException(
                            LocalizationManager.GetString(
                                "Security.InvalidExtension"));
                    }

                    contentOffset = sizeof(int) + extensionLength;
                    contentLength = parsed.PayloadLength - contentOffset;
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public string OriginalExtension { get; }

            public override bool CanRead => !disposed;
            public override bool CanSeek => !disposed;
            public override bool CanWrite => false;
            public override long Length
            {
                get
                {
                    lock(syncRoot)
                    {
                        ObjectDisposedException.ThrowIf(disposed, this);
                        return contentLength;
                    }
                }
            }

            public override long Position
            {
                get
                {
                    lock(syncRoot)
                    {
                        ObjectDisposedException.ThrowIf(disposed, this);
                        return position;
                    }
                }
                set
                {
                    lock(syncRoot)
                    {
                        ObjectDisposedException.ThrowIf(disposed, this);
                        if(value < 0)
                            throw new ArgumentOutOfRangeException(nameof(value));
                        position = value;
                    }
                }
            }

            public override int Read(byte[] buffer, int offset, int count) =>
                Read(buffer.AsSpan(offset, count));

            public override int Read(Span<byte> buffer)
            {
                lock(syncRoot)
                {
                    ObjectDisposedException.ThrowIf(disposed, this);
                    if(buffer.IsEmpty || position >= contentLength)
                        return 0;

                    int requested = (int)Math.Min(
                        buffer.Length,
                        contentLength - position);
                    int copied = 0;
                    while(copied < requested)
                    {
                        long payloadPosition = contentOffset + position;
                        long chunkIndex = payloadPosition / parsed.ChunkSize;
                        int chunkOffset = (int)(payloadPosition % parsed.ChunkSize);
                        LoadChunk(chunkIndex);

                        int available = Math.Min(
                            cachedChunkLength - chunkOffset,
                            requested - copied);
                        plaintext.AsSpan(chunkOffset, available)
                            .CopyTo(buffer[copied..]);
                        copied += available;
                        position += available;
                    }

                    return copied;
                }
            }

            public override ValueTask<int> ReadAsync(
                Memory<byte> buffer,
                CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.FromResult(Read(buffer.Span));
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                lock(syncRoot)
                {
                    ObjectDisposedException.ThrowIf(disposed, this);
                    long newPosition;
                    try
                    {
                        newPosition = origin switch
                        {
                            SeekOrigin.Begin => offset,
                            SeekOrigin.Current => checked(position + offset),
                            SeekOrigin.End => checked(contentLength + offset),
                            _ => throw new ArgumentOutOfRangeException(nameof(origin))
                        };
                    }
                    catch(OverflowException exception)
                    {
                        throw new IOException(
                            "Недопустимая позиция потока.",
                            exception);
                    }

                    if(newPosition < 0)
                        throw new IOException("Нельзя перейти до начала потока.");
                    position = newPosition;
                    return position;
                }
            }

            public override void Flush()
            {
                lock(syncRoot)
                    ObjectDisposedException.ThrowIf(disposed, this);
            }

            public override void SetLength(long value) =>
                throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) =>
                throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                lock(syncRoot)
                {
                    if(disposed)
                    {
                        base.Dispose(disposing);
                        return;
                    }

                    disposed = true;
                    if(disposing)
                    {
                        aes.Dispose();
                        input.Dispose();
                    }

                    CryptographicOperations.ZeroMemory(key);
                    CryptographicOperations.ZeroMemory(plaintext);
                    CryptographicOperations.ZeroMemory(ciphertext);
                    CryptographicOperations.ZeroMemory(tag);
                    CryptographicOperations.ZeroMemory(nonce);
                    cachedChunkIndex = -1;
                    cachedChunkLength = 0;
                    base.Dispose(disposing);
                }
            }

            private void LoadChunk(long chunkIndex)
            {
                if(cachedChunkIndex == chunkIndex)
                    return;
                if(chunkIndex < 0 || chunkIndex >= chunkCount)
                    throw new IOException("Запрошен отсутствующий блок файла.");

                CryptographicOperations.ZeroMemory(plaintext);
                long payloadStart = checked(chunkIndex * parsed.ChunkSize);
                int expectedLength = (int)Math.Min(
                    parsed.ChunkSize,
                    parsed.PayloadLength - payloadStart);
                long recordOffset = checked(
                    HeaderSize +
                    chunkIndex *
                    (parsed.ChunkSize + RecordHeaderSize +
                     SecureFileFormat.GcmTagSize));

                input.Position = recordOffset;
                input.ReadExactly(recordHeader);
                byte flags = recordHeader[0];
                int storedLength = BinaryPrimitives.ReadInt32LittleEndian(
                    recordHeader.AsSpan(1));
                bool isFinal = chunkIndex == chunkCount - 1;
                if(flags != (isFinal ? FinalChunkFlag : 0) ||
                   storedLength != expectedLength)
                {
                    throw new CryptographicException(
                        "Некорректная структура блока.");
                }

                input.ReadExactly(ciphertext.AsSpan(0, storedLength));
                input.ReadExactly(tag);
                CreateNonce(parsed.BaseNonce, (ulong)chunkIndex, nonce);
                BinaryPrimitives.WriteUInt64LittleEndian(
                    associatedData.AsSpan(HeaderSize),
                    (ulong)chunkIndex);
                recordHeader.CopyTo(
                    associatedData.AsSpan(HeaderSize + sizeof(ulong)));
                aes.Decrypt(
                    nonce,
                    ciphertext.AsSpan(0, storedLength),
                    tag,
                    plaintext.AsSpan(0, storedLength),
                    associatedData);

                cachedChunkIndex = chunkIndex;
                cachedChunkLength = storedLength;
            }
        }

        private sealed record StagedEncryption(
            string TemporaryPath,
            string OutputPath);

        private sealed record ParsedHeader(
            KeyDerivationParameters Parameters,
            byte[] Salt,
            byte[] BaseNonce,
            int ChunkSize,
            long PayloadLength);
    }
}
