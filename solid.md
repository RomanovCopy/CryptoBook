# CryptoBook · Разделение ответственности в проводнике

**Статус на 24.12.2026** — исходные показатели зафиксированы, [ExplorerSelectionService](CryptoBook/Services/ExplorerSelectionService.cs) выделен. Результаты этапов 0 и 1 приведены в конце документа. Этапы 2–8 остаются в плане.

## Как начать в новом чате

Для продолжения можно отправить такое задание.

> Прочитай `solid.md` в корне CryptoBook. Проверь Git, инструкции и результаты этапов 0 и 1. Выполни этап 2, сохрани поведение WPF и сравни уведомления коллекций с исходными замерами. Покажи изменённые файлы, результаты проверок, ограничения и следующий шаг. Остальные этапы пока оставь в плане.

Документ описывает предложенную последовательность работ. Объём реализации определяет запрос в новом чате. Перед продолжением сверь уже выполненные изменения с кодом и результатами проверок.

## Исходное состояние

Репозиторий `D:\VisualStudio\Проекты\CryptoBook`, ветка `updates`, коммит `2aba6d3bdb7c68b6b314d39938da8ace68702792`. На момент анализа использовался SDK .NET 10.0.405. Версию SDK и настройки запуска тестов задаёт [global.json](global.json). Номера строк ниже относятся к этому коммиту.

| Файл | Что обнаружено |
|---|---|
| [FileExplorerModel.cs](CryptoBook/Models/FileExplorerModel.cs#L22) | 2 735 строк, [21 параметр конструктора](CryptoBook/Models/FileExplorerModel.cs#L170), 26 методов команд `async void` |
| [FileExplorerModel.Archives.cs](CryptoBook/Models/FileExplorerModel.Archives.cs) | Ещё 138 строк того же класса. Всего 2 873 строки |
| [IFileExplorerModel.cs](CryptoBook/Interfaces/IFileExplorerModel.cs) | В одном контракте объединены состояние, навигация, выполнение команд и проверка их доступности |
| [FileExplorerViewModel.cs](CryptoBook/ViewModels/FileExplorerViewModel.cs#L21) | 1 094 строки. Уже управляет фильтрацией, плоским списком, предпросмотром, режимами выбора и привязками команд |

**Цель** — дать каждому компоненту одну понятную причину для изменения. Например, изменение правил выделения не должно требовать правок в механизме восстановления файлов. Массовый перенос методов в `FileExplorerViewModel` лишь переместит проблему.

## Предлагаемая архитектура

| Компонент | Ответственность | Действие |
|---|---|---|
| `FileExplorerModel` | Наблюдаемое состояние проводника | Упростить |
| `FileExplorerViewModel` | Команды, привязки, взаимодействие с интерфейсом | Переработать |
| `ExplorerNavigationService` | Навигация, история, адресная строка, доступность каталогов | Создать |
| [ExplorerSelectionService](CryptoBook/Services/ExplorerSelectionService.cs) | Выделение, подписки, кеширование, доступность операций | Выделен на этапе 1 |
| `ExplorerArchiveService` | Открытие архивов, управление сеансами, освобождение ресурсов | Создать |
| `ExplorerRefreshService` | Загрузка и синхронизация содержимого каталогов | Создать |
| `ExplorerFileSecurityService` | Сценарии шифрования, расшифровки и создания защищённых копий | Создать |
| `FileOperationCoordinator` | Копирование, перемещение, удаление, восстановление | Расширить при необходимости |

### Что уже реализовано

| Существующий компонент | Что можно переиспользовать |
|---|---|
| [FileExplorerNavigationHistory](CryptoBook/Models/FileExplorerNavigationHistory.cs) | История переходов |
| [FileExplorerSelection](CryptoBook/Services/FileExplorerSelection.cs) | Кеширование выделения и прав |
| [FileExplorerSelectionPolicy](CryptoBook/Services/FileExplorerSelectionPolicy.cs) | Нормализация выделения |
| [FileOperationCoordinator](CryptoBook/Services/FileOperationCoordinator.cs) | Координация файловых операций |
| [FileSecurityService](CryptoBook/Services/FileSecurityService.cs) | Выполнение шифрования и расшифровки |
| [DecryptionExportService](CryptoBook/Services/DecryptionExportService.cs) | Подготовка и экспорт расшифрованных документов |
| [ArchiveStorageProvider](CryptoBook/Services/ArchiveStorageProvider.cs) | Работа с содержимым архивов |
| [StoragePathDisplayService](CryptoBook/Services/StoragePathDisplayService.cs) | Формирование отображаемых путей |
| [AsyncRelayCommand](CryptoBook/Infrastructure/AsyncRelayCommand.cs) | Асинхронные команды и отмена |

Новые сервисы должны использовать существующую реализацию прикладных операций, исключая дублирование логики.

### Границы и время жизни

- В [Startup.cs](CryptoBook/Injections/Startup.cs#L71) модель и ViewModel зарегистрированы через `InstancePerLifetimeScope`. Для сервисов, хранящих состояние окна или подписки, использовать ту же область жизни. Проверить изоляцию двух одновременно открытых окон.
- [ArchiveStorageProvider](CryptoBook/Injections/Startup.cs#L359), [FileSecurityService](CryptoBook/Injections/Startup.cs#L407) и [FileOperationCoordinator](CryptoBook/Injections/Startup.cs#L425) остаются общими. Не хранить в них ссылку на модель, выделение или окно. Передавать данные конкретной операции и, когда нужно, ожидаемый через `await` вызов синхронизации.
- [FileExplorerService](CryptoBook/Services/FileExplorerService.cs) открывает окна и диалоги выбора. Сохранить его существующую роль. Учитывать режимы управления, выбора файла и папки, а также повторный выбор для медиаплеера.
- Сохранить один источник данных для каждого свойства. Например, сервис выделения может владеть подготовленным снимком, а модель предоставлять его привязкам. Не дублировать списки и подписки в нескольких компонентах.
- По мере переноса обновлять [контракт модели](CryptoBook/Interfaces/IFileExplorerModel.cs), [ViewModel](CryptoBook/ViewModels/FileExplorerViewModel.cs), регистрацию в Autofac и тесты. Сохранять имена и назначение команд, используемых в [FileExplorer.xaml](CryptoBook/Views/FileExplorer.xaml).

## План рефакторинга

### Этап 0. Зафиксировать текущее поведение

**Риск низкий.**

- Выполнить исходную Release-сборку и полный набор тестов.
- Зафиксировать показатели производительности выделения и обновления каталогов.
- Дополнить регрессионные тесты для связанных сценариев.
- Подготовить архитектурные тесты к перемещению методов.

[FileExplorerArchitectureTests](CryptoBook.Tests/FileExplorerArchitectureTests.cs) проверяет защищённое открытие файлов и подтверждение безвозвратного удаления на устройстве через команды. Для части других гарантий остались проверки исходного кода. При следующих переносах по возможности проверять поведение через вызов команды и наблюдаемый результат.

[FileExplorerDeviceAvailabilityTests](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs#L197) и [FileExplorerProgressTests](CryptoBook.Tests/FileExplorerProgressTests.cs#L238) создают модель через рефлексию. При изменении конструктора проверить подстановку реальных сервисов и заглушек. В [DriveRefreshTests](CryptoBook.Tests/DriveRefreshTests.cs#L146) используется прокси интерфейса модели.

**Готово, когда** известны исходный коммит, результаты сборки и тестов, отдельно записаны существующие сбои. Для сравнения сохранить число обращений к провайдеру при выделении и число уведомлений коллекции при обновлении. Команды приведены в конце документа.

### Этап 1. Выделить ExplorerSelectionService

**Риск низкий. Первый этап изменения кода проводника.**

1. Перенести [создание снимка, подписки и обработку изменений](CryptoBook/Models/FileExplorerModel.cs#L92), [получение объектов для операций](CryptoBook/Models/FileExplorerModel.cs#L2608) и относящиеся к выделению [условия доступности команд](CryptoBook/Models/FileExplorerModel.cs#L226).
2. Переиспользовать `FileExplorerSelection` и `FileExplorerSelectionPolicy`. Сохранить различие между всеми выделенными строками, верхнеуровневыми объектами и допустимыми объектами операции. Команда из дерева может передать собственный элемент.
3. При смене пути пересчитывать состав операции, при изменении прав, родителя или режима редактирования обновлять разрешения. Повторный `CanExecute` на том же снимке не должен заново обходить родителей. Учитывать закрытый архив даже без уведомления от элемента.
4. Отделить правила выделения от состояния окна, ключа и буфера обмена. При смене выделения и закрытии окна снять подписки. Обновить WPF-команды при изменении доступности.

**Приёмка.** Выделение родителя вместе с потомками не создаёт дубликатов операции. Устаревший путь блокирует обработку всей выборки. Сохраняются различия регистра в Android и эквивалентность путей MTP. В существующем сценарии с 1 001 элементом повторный опрос команд и копирование дают ноль дополнительных вызовов `GetComparisonKey` и `GetParent`. Добавить проверку отписки при закрытии окна, если она ещё не покрыта.

**Тесты** — [FileExplorerSelectionCommandTests](CryptoBook.Tests/FileExplorerSelectionCommandTests.cs#L23), [FileExplorerSelectionPolicyTests](CryptoBook.Tests/FileExplorerSelectionPolicyTests.cs), [FileExplorerDeviceAvailabilityTests](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs).

### Этап 2. Выделить ExplorerRefreshService

**Риск средний.** Перенести [первичную загрузку](CryptoBook/Models/FileExplorerModel.cs#L1682), [обновление контейнеров](CryptoBook/Models/FileExplorerModel.cs#L2458), поиск затронутых каталогов и обновление существующих элементов. Для сравнения использовать ключи провайдера. Сохранить обработку событий мониторинга до и после синхронизации.

Во ViewModel оставить [обновление ChildrenView и плоского списка](CryptoBook/ViewModels/FileExplorerViewModel.cs#L313). Завершения обновления и отрисовки нужно дождаться до закрытия окна прогресса, в том числе при отмене с частичным результатом.

**Приёмка.** После операции дерево и список соответствуют фактическому содержимому. При пакетном обновлении 10 000 элементов сохраняется один `Reset` в сценариях добавления и синхронизации. Одиночные события мониторинга сохраняют точечные уведомления.

**Тесты** — [FileExplorerCollectionPerformanceTests](CryptoBook.Tests/FileExplorerCollectionPerformanceTests.cs), [FileExplorerProgressTests](CryptoBook.Tests/FileExplorerProgressTests.cs), [FileExplorerFlatViewTests](CryptoBook.Tests/FileExplorerFlatViewTests.cs).

### Этап 3. Выделить ExplorerArchiveService

**Риск средний.** Перенести из [архивной части модели](CryptoBook/Models/FileExplorerModel.Archives.cs) открытие и повторное использование архива, запрос пароля, регистрацию корня, освобождение сеансов перед удалением и при закрытии окна.

Сейчас [NavigateAsync](CryptoBook/Models/FileExplorerModel.cs#L1146) может вызвать [OpenArchiveAsync](CryptoBook/Models/FileExplorerModel.Archives.cs#L29), который снова вызывает `NavigateAsync`. Разорвать эту связь. Сервис архивов возвращает расположение открытого корня. Вызывающая сторона на этапе 3, а затем сервис навигации на этапе 4, присоединяет корень к дереву и выполняет переход. При закрытии источника передать навигации сведения о закрытых сеансах и доступной родительской папке.

**Приёмка.** Отмена ввода пароля не меняет текущую папку. Повторное открытие не дублирует узел. После удаления архива история не ведёт в закрытый сеанс. Закрытие одного проводника сохраняет сеансы другого.

**Тесты** — [ArchiveExplorerWindowTests](CryptoBook.Tests/ArchiveExplorerWindowTests.cs#L103), [ArchiveUpdatingTests](CryptoBook.Tests/ArchiveUpdatingTests.cs), [ArchiveSnapshotTests](CryptoBook.Tests/ArchiveSnapshotTests.cs).

### Этап 4. Выделить ExplorerNavigationService

**Риск повышенный.** Перенести [навигационные команды](CryptoBook/Models/FileExplorerModel.cs#L372), [разрешение пути, историю и ошибки](CryptoBook/Models/FileExplorerModel.cs#L1146), [отслеживание доступности](CryptoBook/Models/FileExplorerModel.cs#L1450). Сохранить последовательную обработку переходов, отмену при закрытии окна и отписку от корневого диска и коллекций.

Использовать существующие `FileExplorerNavigationHistory`, [FileExplorerNavigationErrorClassifier](CryptoBook/Services/FileExplorerNavigationErrorClassifier.cs) и `StoragePathDisplayService`. Разделять редактируемый адрес, отображаемый путь и идентификатор хранилища. Записывать успешный переход в историю только после загрузки каталога.

**Приёмка.** Назад, вперёд, вверх, ввод адреса, переход к документу и возврат в последнюю папку работают для поддерживаемых хранилищ. При загрузке окна сначала обновляются диски. Неудачный переход сохраняет историю. Программный выбор узла не вызывает повторную навигацию. Отключение устройства блокирует команды, повторное подключение позволяет восстановить доступ.

**Тесты** — [история](CryptoBook.Tests/FileExplorerNavigationHistoryTests.cs), [ошибки](CryptoBook.Tests/FileExplorerNavigationErrorTests.cs), [дерево](CryptoBook.Tests/FileExplorerTreeViewInteractionTests.cs), [доступность устройств](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs), [обновление дисков](CryptoBook.Tests/DriveRefreshTests.cs).

### Этап 5. Выделить ExplorerFileSecurityService

**Риск повышенный.** Перенести управление сценариями [защищённого копирования](CryptoBook/Models/FileExplorerModel.cs#L742), [шифрования и расшифровки](CryptoBook/Models/FileExplorerModel.cs#L1781), [экспорта](CryptoBook/Models/FileExplorerModel.cs#L2044) и [очистки временных данных](CryptoBook/Models/FileExplorerModel.cs#L2159). Использовать `IFileSecurityService` и `IDecryptionExportService`. Сохранить действующий формат файлов, проверки прав, выбор назначения и все подтверждения замены источника.

**Приёмка.** Проверить одиночную и пакетную обработку, сохранение копии и замену, отказ от подтверждения, ошибку и отмену после частичного выполнения. Исходные данные и временные файлы обрабатываются по существующим правилам. Секреты и расшифрованное содержимое не попадают в журналы. Проверять на тестовых данных.

**Тесты** — [FileSecurityServiceBatchTests](CryptoBook.Tests/FileSecurityServiceBatchTests.cs), [PortableFileSecurityTests](CryptoBook.Tests/PortableFileSecurityTests.cs), [DecryptionExportServiceTests](CryptoBook.Tests/DecryptionExportServiceTests.cs), [FileExplorerProgressTests](CryptoBook.Tests/FileExplorerProgressTests.cs#L103).

### Этап 6. Завершить разделение файловых операций

**Риск повышенный.** Разобрать [буфер обмена, удаление и восстановление](CryptoBook/Models/FileExplorerModel.cs#L546), [создание и переименование](CryptoBook/Models/FileExplorerModel.cs#L822), [перемещение](CryptoBook/Models/FileExplorerModel.cs#L1010) и [перетаскивание](CryptoBook/Models/FileExplorerModel.cs#L2556). Сохранить существующий [контракт координатора](CryptoBook/Interfaces/IFileOperationCoordinator.cs) там, где он уже покрывает сценарий. Для создания и переименования использовать `IFileManagerService` и операции провайдера архивов.

Учитывать, что координатор также использует [медиаплеер](CryptoBook/Models/MediaPlayerModel.cs#L36). Сохранить вызов освобождения архивов перед удалением, журнал локальных операций, подтверждения для разных хранилищ и обновление путей открытого, закреплённых и недавних документов.

**Приёмка.** Проверить конфликты имён, недоступную корзину, запрет переноса в собственный подкаталог, отмену, частичные результаты и восстановление после сбоя. Ошибка обновления интерфейса не должна скрывать уже выполненные изменения файлов.

**Тесты** — [FileOperationCoordinatorTests](CryptoBook.Tests/FileOperationCoordinatorTests.cs), [LocalOperationRecoveryTests](CryptoBook.Tests/LocalOperationRecoveryTests.cs), [DeviceFileReplacementTests](CryptoBook.Tests/DeviceFileReplacementTests.cs), [BatchRenameDocumentLinksTests](CryptoBook.Tests/BatchRenameDocumentLinksTests.cs).

### Этап 7. Завершить перенос команд во ViewModel

**Риск средний.** Переносить команды вместе с соответствующими сервисами на этапах 1–6. На этом этапе проверить оставшиеся команды и убрать временные делегирующие методы. Асинхронные операции возвращают `Task` или `Task<T>`. Синхронные команды могут остаться на `RelayCommand`.

[RelayCommand](CryptoBook/Infrastructure/RelayCommand.cs#L17) подписывается на `CommandManager.RequerySuggested`. [AsyncRelayCommand](CryptoBook/Infrastructure/AsyncRelayCommand.cs#L28) имеет собственное событие `CanExecuteChanged` и блокирует повторный запуск во время выполнения. Для переведённых команд явно обновлять доступность, обрабатывать `ExecutionFailed` и связывать отмену с закрытием окна. Для быстрого выбора узлов и предпросмотра проверить, что последнее действие пользователя не теряется.

**Приёмка.** Проверить панели, контекстные меню, клавиатуру, двойной щелчок, обновление кнопок при смене выделения, ключа и состояния устройства. Проверить отмену и отсутствие обращений к закрытому окну. Сохранить открытие файлов через `IWorkspaceFileOpenService`.

**Тесты** — [AsyncRelayCommandTests](CryptoBook.Tests/AsyncRelayCommandTests.cs), [FileExplorerOpenWithWindowTests](CryptoBook.Tests/FileExplorerOpenWithWindowTests.cs), [WorkspaceFileOpenServiceTests](CryptoBook.Tests/WorkspaceFileOpenServiceTests.cs), [FileExplorerArchitectureTests](CryptoBook.Tests/FileExplorerArchitectureTests.cs).

### Этап 8. Упростить модель и проверить результат

**Риск низкий после переноса поведения.** Удалить неиспользуемые зависимости и дублирование. Оставить наблюдаемое состояние окна, каталога, выделения, параметров отображения и ошибок. Учесть [IModel](CryptoBook/Interfaces/IModel.cs), который требует методы жизненного цикла окна. При изменении наследования `IFileExplorerModel` проверить потребителей и не менять контракт остальных моделей без необходимости.

Проверить [загрузку и сохранение настроек](CryptoBook/Models/FileExplorerModel.cs#L1613), отписку, закрытие во время операции и повторное открытие. Прогнать [WindowLayoutDefaultsTests](CryptoBook.Tests/WindowLayoutDefaultsTests.cs) и полный комплект Release-тестов.

**Целевой результат.** В модели нет асинхронных методов команд `async void` и прикладных файловых операций. Навигацию, выделение и архивные сеансы можно тестировать независимо. Предварительные ориентиры для модели — 200–400 строк и 0–4 параметра конструктора. Это оценка, а не критерий готовности. Не объединять несвязанные зависимости в один объект ради уменьшения числа параметров.

## Команды проверки

Выполнять из корня репозитория в PowerShell. Порядок сборки и полного прогона взят из [CONTRIBUTING.md](CONTRIBUTING.md#L40). Перед изменениями сохранить пользовательские правки и установить актуальное состояние рабочего дерева.

```powershell
git status --short --branch
git log -1 --oneline
dotnet --version
dotnet restore CryptoBook/CryptoBook.sln --locked-mode
dotnet build CryptoBook/CryptoBook.sln -c Release --no-restore
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-baseline
```

Для быстрой проверки этапа 1 после пересборки тестового проекта можно запустить выбранные классы тем же способом, что и в скрипте проекта.

```powershell
dotnet build CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-restore
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.FileExplorerSelectionPolicyTests `
    -class CryptoBook.Tests.FileExplorerSelectionCommandTests `
    -class CryptoBook.Tests.FileExplorerDeviceAvailabilityTests `
    -class CryptoBook.Tests.FileExplorerArchitectureTests
```

После каждого этапа проверить затронутые сценарии и `git diff --check`. Для итогового сравнения повторить полную Release-сборку и [Run-ReleaseTests.ps1](tools/Run-ReleaseTests.ps1) с отдельной папкой отчётов, например `artifacts/TestResults/solid-final`. Скрипт изолирует группы WPF-тестов в отдельных процессах и пишет отчёты TRX.

## Что передать следующему чату

После выполненного этапа записать номер этапа и фактический коммит или состояние незакоммиченных изменений, изменённые файлы, команды и результаты проверок, пути к отчётам, нерешённые вопросы и следующий шаг. Отдельно указать, какие проверки проводились с заглушками, на реальном устройстве или вручную в WPF.

### Результаты этапов 0 и 1 от 24.12.2026

Рабочая ветка `updates`, базовый коммит `10cf5d1c47641ff61ac582fd9e7a653949bf4f25`, SDK .NET 10.0.405. Перед началом в рабочем дереве уже был переименован `solid..md` в `solid.md` без изменения содержимого. Переименование сохранено. Результаты этапов находятся в рабочем дереве без коммита.

**Этап 0.** Восстановление зависимостей с `--locked-mode` и Release-сборка решения прошли без ошибок и предупреждений. Для доступа MSBuild к реестру Windows SDK потребовался запуск вне песочницы. Исходный полный прогон прошёл без сбоев и пропусков, 1 651 тест в 14 процессах. Отчёты находятся в `artifacts/TestResults/solid-baseline/`, журнал в `artifacts/solid-baseline.log`.

До изменения кода приложения расширены [архитектурные проверки](CryptoBook.Tests/FileExplorerArchitectureTests.cs), [тесты команд](CryptoBook.Tests/FileExplorerSelectionCommandTests.cs), [проверки уведомлений](CryptoBook.Tests/FileExplorerCollectionPerformanceTests.cs) и [тесты окон](CryptoBook.Tests/FileExplorerOpenWithWindowTests.cs). После сборки тестового проекта выполнены два запуска `dotnet run` по образцу выше с `-reporter verbose -result-trx`.

- В `artifacts/TestResults/solid-stage0.trx` прошли 112 тестов. К четырём классам из примера добавлены `FileExplorerProgressTests`, `FileExplorerCollectionPerformanceTests`, `DriveRefreshTests` и `ArchiveBrowsingTests`.
- В `artifacts/TestResults/solid-stage0-windows.trx` прошли два теста `FileExplorerOpenWithWindowTests` в отдельном процессе.

**Этап 1.** [Сервис выделения](CryptoBook/Services/ExplorerSelectionService.cs) зарегистрирован в [Autofac](CryptoBook/Injections/Startup.cs) на область жизни окна. [Модель](CryptoBook/Models/FileExplorerModel.cs) предоставляет снимок привязкам. [ViewModel](CryptoBook/ViewModels/FileExplorerViewModel.cs) использует тот же сервис, учитывает доступность каталога и обновляет команды. Из [контракта модели](CryptoBook/Interfaces/IFileExplorerModel.cs) удалены перенесённые проверки. Ручная сборка зависимостей обновлена в [FileExplorerDeviceAvailabilityTests](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs), [FileExplorerProgressTests](CryptoBook.Tests/FileExplorerProgressTests.cs) и [DriveRefreshTests](CryptoBook.Tests/DriveRefreshTests.cs).

[FileExplorerSelection](CryptoBook/Services/FileExplorerSelection.cs) и [FileExplorerSelectionPolicy](CryptoBook/Services/FileExplorerSelectionPolicy.cs) сохраняют все строки для интерфейса и определяют объекты операции. Непригодный путь, включая пустой, блокирует выборку целиком. При смене пути снимок пересчитывается, при изменении прав, родителя и режима редактирования обновляются только разрешения. Проверка открытых сеансов архива выполняется и без уведомления от строки. При смене выделения, закрытии окна или освобождении области Autofac подписки снимаются.

**Сравнение замеров.** Счётчик `IStorageFacade` подключён и к проводнику, и к [буферу обмена](CryptoBook/Services/FileClipboardService.cs). Ранее общий буфер получал хранилище из корневой области Autofac, и счётчик теста пропускал один вызов. Теперь [IFileClipboardService](CryptoBook/Interfaces/IFileClipboardService.cs) принимает подготовленные объекты для копирования и вырезания. Буфер сохраняет только строки путей. Для обычных списков путей `SetCopy` и `SetMove` по-прежнему проверяют ключи провайдера.

| Сценарий | До переноса | После переноса |
|---|---|---|
| Выделение папки и 1 000 вложенных файлов, вызовы `GetComparisonKey` / `GetParent` | 1 005 / 1 004 | 1 005 / 1 004 |
| 10 повторных опросов команд, те же вызовы | 0 / 0 | 0 / 0 |
| Копирование в буфер, те же вызовы | 1 / 0 | 0 / 0 |
| Изменение родителя и прав, те же вызовы | 0 / 0 | 0 / 0 |
| Добавление 10 000 объектов, вычисления ключа / уведомления | 10 000 / 1 `Reset` | 10 000 / 1 `Reset` |
| Синхронизация 10 000 объектов с заменой половины, вычисления ключа / уведомления | 45 000 / 1 `Reset` | 45 000 / 1 `Reset` |

Замеры используют счётчики вызовов и событий на тестовых данных. Одиночные добавление и удаление дают по одному событию `Add` и `Remove` соответственно. Автоматические WPF-тесты открывали два окна проводника, проверяли независимое выделение, закрытие одного окна, команды и контекстное меню. Закрытие архива проверено на тестовом ZIP. Для проверки маршрута открытия и подтверждения удаления использованы заглушки. Сравнение Android и MTP проверено на тестовых локаторах, отключение устройства — с имитацией MTP. Физические устройства и ручной проход по интерфейсу в эти проверки не входили.

**Проверки после переноса.** Повторный запуск восьми классов дал 112 из 112 в `artifacts/TestResults/solid-stage1.trx`. После добавления проверок кнопок и команд для устройств прошли 8 из 8 тестов `FileExplorerSelectionCommandTests` и `FileExplorerOpenWithWindowTests` в `artifacts/TestResults/solid-stage1-commands.trx`. Числа из разных запусков не суммируются. Итоговая сборка `dotnet build CryptoBook/CryptoBook.sln -c Release --no-restore` прошла без ошибок и предупреждений.

Первый полный запуск после переноса через `./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-final` дал 1 659 из 1 660, все проверки проводника прошли. В [SearchAsync_TruncatesOnlyAfterAnExtraActualMatch](CryptoBook.Tests/WorkspaceContentSearchServiceTests.cs#L148) второй поиск сразу после создания файла вернул `IsTruncated == false`. На исходном запуске этот тест прошёл. В отдельном повторе `-class CryptoBook.Tests.WorkspaceContentSearchServiceTests` прошли 20 из 20 (`artifacts/TestResults/solid-search-recheck.trx`). Возможна задержка [уведомления Windows](CryptoBook/Services/WorkspaceChangeNotification.cs), причина не подтверждена. Поиск и его тесты не изменялись.

Во втором полном запуске с параметром `-ResultsDirectory artifacts/TestResults/solid-final-recheck` прошли 1 659 из 1 660. Первая ошибка не повторилась. В [SearchAsync_CancelledRefreshIsRetriedWithoutAnotherChange](CryptoBook.Tests/WorkspaceContentSearchServiceTests.cs#L444) после изменения файла не возникло ожидаемое исключение отмены. Отдельная проверка `WorkspaceChangeNotification.IsUnchanged` сразу после `File.WriteAllTextAsync` не воспроизвела задержку ни в 80 циклах создания и перезаписи в каталоге проекта, ни в 160 циклах во временном каталоге песочницы. Журналы находятся в `artifacts/solid-notification-check.log` и `artifacts/solid-notification-temp.log`. Оба нестабильных теста стоит исследовать отдельно при обычной параллельной нагрузке.

**Контрольный полный прогон** прошёл без пропусков, 1 660 из 1 660 в 14 процессах. Для этого запуска в отдельном процессе PowerShell уменьшено число потоков xUnit с восьми до четырёх. Настройки проекта не менялись.

```powershell
$env:DOTNET_PROCESSOR_COUNT = '4'
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-final-4cpu
```

Списки тестов во всех трёх полных прогонах после переноса совпадают. Сводка по группам из 56 отчётов TRX, включая исходный прогон, сохранена локально в `artifacts/TestResults/solid-comparison.csv`. В `artifacts/solid-final-4cpu.log` подтверждены результаты замеров из таблицы. Проверка `git diff --check` прошла. Имена команд WPF и разметка окна сохранены.

**Следующий шаг** — этап 2, выделение `ExplorerRefreshService`. Сравнить результаты с таблицей, проверить точечные уведомления мониторинга и ожидание обновления представления в окне прогресса. Этап 2 не начат.
