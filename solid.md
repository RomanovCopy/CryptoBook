# CryptoBook · Разделение ответственности в проводнике

**Статус на 27.12.2026** — этапы 0–8 выполнены. В модели остались наблюдаемое состояние и жизненный цикл окна. Команды находятся во ViewModel. Навигация, выделение, архивы, файловые операции и синхронизация представления разделены по сервисам. [Результаты этапа 8 и сравнение с исходным состоянием](#результаты-этапа-8-от-27122026) приведены в конце документа.

## Как проверить результат

План ниже сохранён для сверки с реализацией. Перед повторным прогоном проверь ветку, коммит и локальные изменения. [Команды проверки](#команды-проверки) выполняются из корня проекта. Для нового запуска укажи отдельный каталог отчётов.

## Исходное состояние

Репозиторий `D:\VisualStudio\Проекты\CryptoBook`, ветка `updates`, коммит `2aba6d3bdb7c68b6b314d39938da8ace68702792`. На момент анализа использовался SDK .NET 10.0.405. Версию SDK и настройки запуска тестов задаёт [global.json](global.json). Номера строк ниже относятся к этому коммиту.

| Файл | Что обнаружено |
|---|---|
| [FileExplorerModel.cs](CryptoBook/Models/FileExplorerModel.cs#L22) | 2 735 строк, [21 параметр конструктора](CryptoBook/Models/FileExplorerModel.cs#L170), 26 методов команд `async void` |
| `FileExplorerModel.Archives.cs` | Ещё 138 строк того же класса. Всего 2 873 строки. На этапе 4 файл удалён |
| [IFileExplorerModel.cs](CryptoBook/Interfaces/IFileExplorerModel.cs) | В одном контракте объединены состояние, навигация, выполнение команд и проверка их доступности |
| [FileExplorerViewModel.cs](CryptoBook/ViewModels/FileExplorerViewModel.cs#L21) | 1 094 строки. Уже управляет фильтрацией, плоским списком, предпросмотром, режимами выбора и привязками команд |

**Цель** — дать каждому компоненту одну понятную причину для изменения. Например, изменение правил выделения не должно требовать правок в механизме восстановления файлов. Массовый перенос методов в `FileExplorerViewModel` лишь переместит проблему.

## Предлагаемая архитектура

| Компонент | Ответственность | Действие |
|---|---|---|
| [FileExplorerModel](CryptoBook/Models/FileExplorerModel.cs) | Наблюдаемое состояние и жизненный цикл окна | Упрощена на этапе 8 |
| [FileExplorerViewModel](CryptoBook/ViewModels/FileExplorerViewModel.cs) | Команды, привязки, взаимодействие с интерфейсом | Перенос команд завершён на этапе 7 |
| [ExplorerNavigationService](CryptoBook/Services/ExplorerNavigationService.cs) | Навигация, история, адресная строка, доступность каталогов | Выделен на этапе 4 |
| [ExplorerSelectionService](CryptoBook/Services/ExplorerSelectionService.cs) | Выделение, подписки, кеширование, доступность операций | Выделен на этапе 1 |
| [ExplorerArchiveService](CryptoBook/Services/ExplorerArchiveService.cs) | Открытие архивов, управление сеансами, освобождение ресурсов | Выделен на этапе 3 |
| [ExplorerRefreshService](CryptoBook/Services/ExplorerRefreshService.cs) | Загрузка и синхронизация содержимого каталогов | Выделен на этапе 2 |
| [ExplorerViewSynchronizationService](CryptoBook/Services/ExplorerViewSynchronizationService.cs) | Согласование дерева, доступности восстановления, видимого списка и отрисовки | Выделен на этапе 8 |
| [ExplorerTreeState](CryptoBook/Services/ExplorerTreeState.cs) | Выбранная папка и раскрытые ветви одного окна | Выделен на этапе 8 |
| [ExplorerFileSecurityService](CryptoBook/Services/ExplorerFileSecurityService.cs) | Сценарии шифрования, расшифровки и создания защищённых копий | Выделен на этапе 5 |
| [ExplorerFileOperationService](CryptoBook/Services/ExplorerFileOperationService.cs) | Буфер обмена, переносы, удаление, восстановление и синхронизация окна | Выделен на этапе 6 |
| [ExplorerItemEditService](CryptoBook/Services/ExplorerItemEditService.cs) | Диалоги создания, создание папок и редактирование имени | Выделен на этапе 6 |
| [ExplorerDocumentLinkService](CryptoBook/Services/ExplorerDocumentLinkService.cs) | Ссылки открытого, закреплённых и недавних документов после переименования и восстановления | Выделен на этапе 6 |
| [ExplorerItemOpenService](CryptoBook/Services/ExplorerItemOpenService.cs) | Открытие папок, архивов и файлов, снимок каталога для медиаплеера, запуск системного проводника | Выделен на этапе 7 |
| [FileOperationCoordinator](CryptoBook/Services/FileOperationCoordinator.cs) | Копирование, перемещение, удаление и восстановление для проводника и медиаплеера | Общий экземпляр, контракт сохранён |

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

[FileExplorerDeviceAvailabilityTests](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs) и [FileExplorerProgressTests](CryptoBook.Tests/FileExplorerProgressTests.cs) с этапа 6 создают модель прямым вызовом конструктора. При изменении конструктора проверить подстановку реальных сервисов и заглушек. С этапа 4 [DriveRefreshTests](CryptoBook.Tests/DriveRefreshTests.cs#L146) использует реальную модель и имитацию MTP из тестов доступности устройств.

**Готово, когда** известны исходный коммит, результаты сборки и тестов, отдельно записаны существующие сбои. Для сравнения сохранить число обращений к провайдеру при выделении и число уведомлений коллекции при обновлении. Команды приведены в конце документа.

### Этап 1. Выделить ExplorerSelectionService

**Риск низкий. Первый этап изменения кода проводника.**

1. Перенести [создание снимка, подписки и обработку изменений](CryptoBook/Services/ExplorerSelectionService.cs#L27), [получение объектов для операций](CryptoBook/Services/ExplorerSelectionService.cs#L38) и относящиеся к выделению [условия доступности команд](CryptoBook/Services/FileExplorerSelection.cs).
2. Переиспользовать `FileExplorerSelection` и `FileExplorerSelectionPolicy`. Сохранить различие между всеми выделенными строками, верхнеуровневыми объектами и допустимыми объектами операции. Команда из дерева может передать собственный элемент.
3. При смене пути пересчитывать состав операции, при изменении прав, родителя или режима редактирования обновлять разрешения. Повторный `CanExecute` на том же снимке не должен заново обходить родителей. Учитывать закрытый архив даже без уведомления от элемента.
4. Отделить правила выделения от состояния окна, ключа и буфера обмена. При смене выделения и закрытии окна снять подписки. Обновить WPF-команды при изменении доступности.

**Приёмка.** Выделение родителя вместе с потомками не создаёт дубликатов операции. Устаревший путь блокирует обработку всей выборки. Сохраняются различия регистра в Android и эквивалентность путей MTP. В существующем сценарии с 1 001 элементом повторный опрос команд и копирование дают ноль дополнительных вызовов `GetComparisonKey` и `GetParent`. Добавить проверку отписки при закрытии окна, если она ещё не покрыта.

**Тесты** — [FileExplorerSelectionCommandTests](CryptoBook.Tests/FileExplorerSelectionCommandTests.cs#L23), [FileExplorerSelectionPolicyTests](CryptoBook.Tests/FileExplorerSelectionPolicyTests.cs), [FileExplorerDeviceAvailabilityTests](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs).

### Этап 2. Выделить ExplorerRefreshService

**Риск средний.** Перенести [первичную загрузку](CryptoBook/Services/ExplorerRefreshService.cs#L18), [обновление контейнеров](CryptoBook/Services/ExplorerRefreshService.cs#L36), поиск затронутых каталогов и обновление существующих элементов. Для сравнения использовать ключи провайдера. Сохранить обработку событий мониторинга до и после синхронизации.

Во ViewModel оставить [обновление ChildrenView и плоского списка](CryptoBook/ViewModels/FileExplorerViewModel.cs#L308). Завершения обновления и отрисовки нужно дождаться до закрытия окна прогресса, в том числе при отмене с частичным результатом.

**Приёмка.** После операции дерево и список соответствуют фактическому содержимому. При пакетном обновлении 10 000 элементов сохраняется один `Reset` в сценариях добавления и синхронизации. Одиночные события мониторинга сохраняют точечные уведомления.

**Тесты** — [FileExplorerCollectionPerformanceTests](CryptoBook.Tests/FileExplorerCollectionPerformanceTests.cs), [FileExplorerProgressTests](CryptoBook.Tests/FileExplorerProgressTests.cs), [FileExplorerFlatViewTests](CryptoBook.Tests/FileExplorerFlatViewTests.cs).

### Этап 3. Выделить ExplorerArchiveService

**Риск средний.** Перенести из `FileExplorerModel.Archives.cs` открытие и повторное использование архива, запрос пароля, регистрацию корня, освобождение сеансов перед удалением и при закрытии окна.

До этапа 3 `NavigateAsync` мог вызвать `OpenArchiveAsync`, который снова вызывал `NavigateAsync`. Теперь сервис архивов возвращает расположение открытого корня. На этапе 4 [сервис навигации](CryptoBook/Services/ExplorerNavigationService.cs) взял на себя присоединение корня к дереву, переход к родительской папке и очистку истории после закрытия сеансов.

**Приёмка.** Отмена ввода пароля не меняет текущую папку. Повторное открытие не дублирует узел. После удаления архива история не ведёт в закрытый сеанс. Закрытие одного проводника сохраняет сеансы другого.

**Тесты** — [ArchiveExplorerWindowTests](CryptoBook.Tests/ArchiveExplorerWindowTests.cs#L103), [ArchiveUpdatingTests](CryptoBook.Tests/ArchiveUpdatingTests.cs), [ArchiveSnapshotTests](CryptoBook.Tests/ArchiveSnapshotTests.cs).

### Этап 4. Выделить ExplorerNavigationService

**Риск повышенный.** Перенести [навигационные команды](CryptoBook/ViewModels/FileExplorerViewModel.cs#L527), [разрешение пути, историю и ошибки](CryptoBook/Services/ExplorerNavigationService.cs#L255), [отслеживание доступности](CryptoBook/Services/ExplorerNavigationService.cs#L515). Сохранить последовательную обработку переходов, отмену при закрытии окна и отписку от корневого диска и коллекций.

Использовать существующие `FileExplorerNavigationHistory`, [FileExplorerNavigationErrorClassifier](CryptoBook/Services/FileExplorerNavigationErrorClassifier.cs) и `StoragePathDisplayService`. Разделять редактируемый адрес, отображаемый путь и идентификатор хранилища. Записывать успешный переход в историю только после загрузки каталога.

**Приёмка.** Назад, вперёд, вверх, ввод адреса, переход к документу и возврат в последнюю папку работают для поддерживаемых хранилищ. При загрузке окна сначала обновляются диски. Неудачный переход сохраняет историю. Программный выбор узла не вызывает повторную навигацию. Отключение устройства блокирует команды, повторное подключение позволяет восстановить доступ.

**Тесты** — [история](CryptoBook.Tests/FileExplorerNavigationHistoryTests.cs), [ошибки](CryptoBook.Tests/FileExplorerNavigationErrorTests.cs), [дерево](CryptoBook.Tests/FileExplorerTreeViewInteractionTests.cs), [доступность устройств](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs), [обновление дисков](CryptoBook.Tests/DriveRefreshTests.cs).

### Этап 5. Выделить ExplorerFileSecurityService

**Риск повышенный.** Перенести управление сценариями [защищённого копирования](CryptoBook/Services/ExplorerFileSecurityService.cs#L28), [шифрования и расшифровки](CryptoBook/Services/ExplorerFileSecurityService.cs#L43), [экспорта](CryptoBook/Services/ExplorerFileSecurityService.cs#L158) и [очистки временных данных](CryptoBook/Services/ExplorerFileSecurityService.cs#L207). Использовать `IFileSecurityService` и `IDecryptionExportService`. Сохранить действующий формат файлов, проверки прав, [выбор назначения и все подтверждения замены источника](CryptoBook/Services/ExplorerFileSecurityDialogs.cs).

**Приёмка.** Проверить одиночную и пакетную обработку, сохранение копии и замену, отказ от подтверждения, ошибку и отмену после частичного выполнения. Исходные данные и временные файлы обрабатываются по существующим правилам. Секреты и расшифрованное содержимое не попадают в журналы. Проверять на тестовых данных.

**Тесты** — [ExplorerFileSecurityTests](CryptoBook.Tests/ExplorerFileSecurityTests.cs), [FileSecurityServiceBatchTests](CryptoBook.Tests/FileSecurityServiceBatchTests.cs), [PortableFileSecurityTests](CryptoBook.Tests/PortableFileSecurityTests.cs), [DecryptionExportServiceTests](CryptoBook.Tests/DecryptionExportServiceTests.cs), [FileExplorerProgressTests](CryptoBook.Tests/FileExplorerProgressTests.cs#L127).

### Этап 6. Завершить разделение файловых операций

**Риск повышенный.** Разобрать [буфер обмена, перемещение и перетаскивание](CryptoBook/Services/ExplorerFileOperationService.cs), [удаление и восстановление](CryptoBook/Services/ExplorerFileOperationService.cs#L102), [создание и переименование](CryptoBook/Services/ExplorerItemEditService.cs). Сохранить существующий [контракт координатора](CryptoBook/Interfaces/IFileOperationCoordinator.cs) там, где он уже покрывает сценарий. Для создания и переименования использовать `IFileManagerService` и операции провайдера архивов.

Учитывать, что координатор также использует [медиаплеер](CryptoBook/Models/MediaPlayerModel.cs#L36). Сохранить вызов освобождения архивов перед удалением, журнал локальных операций, подтверждения для разных хранилищ и обновление путей открытого, закреплённых и недавних документов.

**Приёмка.** Проверить конфликты имён, недоступную корзину, запрет переноса в собственный подкаталог, отмену, частичные результаты и восстановление после сбоя. Ошибка обновления интерфейса не должна скрывать уже выполненные изменения файлов.

**Тесты** — [ExplorerFileOperationTests](CryptoBook.Tests/ExplorerFileOperationTests.cs), [FileOperationCoordinatorTests](CryptoBook.Tests/FileOperationCoordinatorTests.cs), [LocalOperationRecoveryTests](CryptoBook.Tests/LocalOperationRecoveryTests.cs), [DeviceFileReplacementTests](CryptoBook.Tests/DeviceFileReplacementTests.cs), [BatchRenameDocumentLinksTests](CryptoBook.Tests/BatchRenameDocumentLinksTests.cs).

### Этап 7. Завершить перенос команд во ViewModel

**Риск средний.** Переносить команды вместе с соответствующими сервисами на этапах 1–6. На этом этапе проверить оставшиеся команды и убрать временные делегирующие методы. Асинхронные операции возвращают `Task` или `Task<T>`. Синхронные команды могут остаться на `RelayCommand`.

[RelayCommand](CryptoBook/Infrastructure/RelayCommand.cs#L17) подписывается на `CommandManager.RequerySuggested`. [AsyncRelayCommand](CryptoBook/Infrastructure/AsyncRelayCommand.cs#L28) имеет собственное событие `CanExecuteChanged` и блокирует повторный запуск во время выполнения. Для переведённых команд явно обновлять доступность, обрабатывать `ExecutionFailed` и связывать отмену с закрытием окна. Для быстрого выбора узлов и предпросмотра проверить, что последнее действие пользователя не теряется.

**Приёмка.** Проверить панели, контекстные меню, клавиатуру, двойной щелчок, обновление кнопок при смене выделения, ключа и состояния устройства. Проверить отмену и отсутствие обращений к закрытому окну. Сохранить открытие файлов через `IWorkspaceFileOpenService`.

**Тесты** — [AsyncRelayCommandTests](CryptoBook.Tests/AsyncRelayCommandTests.cs), [FileExplorerOpenWithWindowTests](CryptoBook.Tests/FileExplorerOpenWithWindowTests.cs), [WorkspaceFileOpenServiceTests](CryptoBook.Tests/WorkspaceFileOpenServiceTests.cs), [FileExplorerArchitectureTests](CryptoBook.Tests/FileExplorerArchitectureTests.cs).

### Этап 8. Упростить модель и проверить результат

**Риск низкий после переноса поведения.** Удалить неиспользуемые зависимости и дублирование. Оставить наблюдаемое состояние окна, каталога, выделения, параметров отображения и ошибок. Учесть [IModel](CryptoBook/Interfaces/IModel.cs), который требует методы жизненного цикла окна. При изменении наследования `IFileExplorerModel` проверить потребителей и не менять контракт остальных моделей без необходимости.

Проверить [загрузку и сохранение настроек](CryptoBook/Models/FileExplorerModel.cs#L144), отписку, закрытие во время операции и повторное открытие. Прогнать [WindowLayoutDefaultsTests](CryptoBook.Tests/WindowLayoutDefaultsTests.cs) и полный комплект Release-тестов.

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

Рабочая ветка `updates`, базовый коммит `10cf5d1c47641ff61ac582fd9e7a653949bf4f25`, SDK .NET 10.0.405. Перед началом в рабочем дереве уже был переименован `solid..md` в `solid.md` без изменения содержимого. Переименование сохранено. Результаты этапов 0 и 1 вошли в коммит `2150f5e7`.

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

Первый полный запуск после переноса через `./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-final` дал 1 659 из 1 660, все проверки проводника прошли. В [SearchAsync_TruncatesOnlyAfterAnExtraActualMatch](CryptoBook.Tests/WorkspaceContentSearchServiceTests.cs#L132) второй поиск сразу после создания файла вернул `IsTruncated == false`. На исходном запуске этот тест прошёл. В отдельном повторе `-class CryptoBook.Tests.WorkspaceContentSearchServiceTests` прошли 20 из 20 (`artifacts/TestResults/solid-search-recheck.trx`). Возможна задержка [уведомления Windows](CryptoBook/Services/WorkspaceChangeNotification.cs), причина не подтверждена. Поиск и его тесты не изменялись.

Во втором полном запуске с параметром `-ResultsDirectory artifacts/TestResults/solid-final-recheck` прошли 1 659 из 1 660. Первая ошибка не повторилась. В [SearchAsync_CancelledRefreshIsRetriedWithoutAnotherChange](CryptoBook.Tests/WorkspaceContentSearchServiceTests.cs#L488) после изменения файла не возникло ожидаемое исключение отмены. Отдельная проверка `WorkspaceChangeNotification.IsUnchanged` сразу после `File.WriteAllTextAsync` не воспроизвела задержку ни в 80 циклах создания и перезаписи в каталоге проекта, ни в 160 циклах во временном каталоге песочницы. Журналы находятся в `artifacts/solid-notification-check.log` и `artifacts/solid-notification-temp.log`. Оба нестабильных теста стоит исследовать отдельно при обычной параллельной нагрузке.

**Контрольный полный прогон** прошёл без пропусков, 1 660 из 1 660 в 14 процессах. Для этого запуска в отдельном процессе PowerShell уменьшено число потоков xUnit с восьми до четырёх. Настройки проекта не менялись.

```powershell
$env:DOTNET_PROCESSOR_COUNT = '4'
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-final-4cpu
```

Списки тестов во всех трёх полных прогонах после переноса совпадают. Сводка по группам из 56 отчётов TRX, включая исходный прогон, сохранена локально в `artifacts/TestResults/solid-comparison.csv`. В `artifacts/solid-final-4cpu.log` подтверждены результаты замеров из таблицы. Проверка `git diff --check` прошла. Имена команд WPF и разметка окна сохранены.

### Результаты этапа 2 от 24.12.2026

Ветка `updates`, исходный коммит `2150f5e7f995de58ec033f68f1dc585ec42b8e5c`, SDK .NET 10.0.404. До начала работы дерево было чистым. Изменения этапа 2 вошли в коммит `6770e28`.

**Изменения.** [ExplorerRefreshService](CryptoBook/Services/ExplorerRefreshService.cs) зарегистрирован [в Autofac](CryptoBook/Injections/Startup.cs) через `InstancePerLifetimeScope`. Сервис загружает дочерние элементы, связывает их с узлом дерева, обновляет существующие объекты по ключам провайдера и дожидается событий мониторинга до и после синхронизации. Поиск затронутых каталогов обходит `DirectoryChildren` от дисков и корней архивов. Для пакетной расшифровки файлов теперь учитывается сама папка назначения.

[Модель](CryptoBook/Models/FileExplorerModel.cs) после операции ждёт обновления загруженных каталогов, представления и итоговой отрисовки. Отмена операции сохраняет это ожидание, закрытие окна его прерывает. В [контракте модели](CryptoBook/Interfaces/IFileExplorerModel.cs) ручное обновление возвращает `Task`. [ViewModel](CryptoBook/ViewModels/FileExplorerViewModel.cs) выполняет `RefreshCommand` через `AsyncRelayCommand` и по-прежнему обновляет `ChildrenView` и плоский список. Разметка и имя команды сохранены.

В [ContainerSystemItem](CryptoBook/DTO/ContainerSystemItem.cs) исправлена воспроизведённая тестом замена файла папкой по тому же пути и обратная замена. При совпадении ключа и типа узла сохраняется существующий объект. Ключи остающихся элементов теперь собираются за один проход.

| Сценарий | До этапа 2 | После этапа 2 |
|---|---|---|
| Добавление 10 000 элементов | 10 000 ключей, 1 `Reset` | 10 000 ключей, 1 `Reset` |
| Синхронизация 10 000 элементов с заменой половины | 45 000 ключей, 1 `Reset` | 35 000 ключей, 1 `Reset` |
| Одиночное создание и удаление | 1 `Add`, 1 `Remove` | 1 `Add`, 1 `Remove` |
| 10 опросов команд и копирование после выделения 1 001 строки | 0 дополнительных вызовов `GetComparisonKey` и `GetParent` | 0 дополнительных вызовов |

**Проверки.** В [тестах коллекций](CryptoBook.Tests/FileExplorerCollectionPerformanceTests.cs) сравнили счётчики до и после переноса. Отдельно повторили замеры через сервис с тестовыми данными. Для проверки порядка событий использовали временный файл и имитацию уведомлений, для массового создания и удаления также запускали настоящий `FileSystemWatcher`. [Архитектурная проверка](CryptoBook.Tests/FileExplorerArchitectureTests.cs) охватывает новый сервис. [Тесты устройств](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs) проверяют обновление узла дерева с имитацией MTP. Различия регистра Android проверены на тестовых локаторах.

[Тесты прогресса](CryptoBook.Tests/FileExplorerProgressTests.cs) сопоставили каталог и плоский список с временными файлами после частичного удаления и имитации сбоя или отмены шифрования. Здесь использованы заглушки прогресса, корзины, шифрования и сканирования. В [тестах окон](CryptoBook.Tests/FileExplorerOpenWithWindowTests.cs) проверены отдельные экземпляры сервиса в двух окнах. При реальном копировании в тестовый каталог окно прогресса оставалось открытым, пока тест задерживал завершение ожидания отрисовки WPF.

Восстановление зависимостей и Release-сборка выполнены вне песочницы без ошибок и предупреждений. Для повторения выборочного запуска после сборки использованы команды ниже. Для исходного замера имя отчёта было `solid-stage2-before.trx`.

```powershell
dotnet restore CryptoBook/CryptoBook.sln --locked-mode
dotnet build CryptoBook/CryptoBook.sln -c Release --no-restore
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.FileExplorerCollectionPerformanceTests `
    -class CryptoBook.Tests.FileExplorerProgressTests `
    -class CryptoBook.Tests.FileExplorerFlatViewTests `
    -class CryptoBook.Tests.FileExplorerDeviceAvailabilityTests `
    -class CryptoBook.Tests.DriveRefreshTests `
    -class CryptoBook.Tests.FileExplorerArchitectureTests `
    -class CryptoBook.Tests.FileExplorerSelectionCommandTests `
    -class CryptoBook.Tests.ArchiveBrowsingTests `
    -reporter verbose -result-trx artifacts/TestResults/solid-stage2.trx
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-stage2-full
git diff --check
```

До изменений прошли 106 из 106 выбранных тестов, после изменений 113 из 113. Журналы замеров сохранены в `artifacts/solid-stage2-before.log` и `artifacts/solid-stage2.log`. Отчёты TRX находятся в `artifacts/TestResults/`.

**Полный прогон** прошёл с первой попытки при штатном параллелизме xUnit в 16 потоков. Все 1 668 тестов в 14 процессах прошли без пропусков, включая 8 новых проверок этапа 2. Сбои поиска, отмеченные на этапе 1, в этом запуске не повторились. Суммы проверены по отчётам в `artifacts/TestResults/solid-stage2-full/`, журнал — `artifacts/solid-stage2-full.log`. Результаты замеров подтвердились. Проверка `git diff --check` прошла.

#### Проверка на физическом Android-устройстве

24.12.2026 на Samsung Galaxy S24 Ultra через USB и Windows MTP прошли три отдельные проверки Release-сборки. Они не входят в число 1 668 тестов.

| Проверка | Результат | Локальный журнал в `artifacts/` |
|---|---|---|
| [WpdIntegrationSmoke](tools/WpdIntegrationSmoke/README.md), полный запуск | Передача между Windows и Android, копирование и перемещение папок, переименование, проверка содержимого, архивы, шифрование и расшифровка TXT и PNG прошли | `solid-stage2-android-wpd.log` |
| `WpdIntegrationSmoke --replacement-only` | При отмене после загрузки и после переименований исходные данные сохранены. Замена при копировании и перемещении в обоих направлениях и на самом устройстве прошла | `solid-stage2-android-replacement.log` |
| Проводник WPF с реальным MTP | Загрузка, обновление отдельной ветви, создание и удаление папки, повторное чтение с сохранением объекта, переход во вложенную папку и обновление плоского списка после переименования прошли | `solid-stage2-android-explorer.log` |

В локальной проверке `artifacts/solid-stage2-device/LiveExplorer.csproj` команды вызваны программно в настоящем окне WPF с настройками в памяти. При закрытии окна прогресса после копирования из Windows и перемещения во вложенную папку на телефоне список и оба загруженных узла уже отражали изменения. Отдельное чтение через WPD подтвердило расположение файла и совпадение байтов. Временные каталоги удалены, контрольное перечисление через Windows показало ноль тестовых папок до и после проверки. ADB, физическое отключение кабеля и ручные действия в интерфейсе не проверялись.

#### Открытие фото и видео с Android

Предыдущие проверки охватывали операции с файлами и обновление списка. Отдельная проверка открытия выявила две причины сбоя. Проводник требовал разрешения на внешний запуск даже для встроенного плеера, а плеер пытался обработать идентификатор файла на устройстве как путь Windows.

`ExplorerSelectionService` и `FileExplorerModel` теперь разрешают внутренний просмотр поддерживаемых фото и видео при наличии `Read` и `RawStreams`. Внешний запуск, редактирование и удаление из плеера для этих файлов недоступны. `WorkspaceFileOpenService`, `MediaSourcePreparationService` и `MediaPlayerModel` используют [DeviceMediaService](CryptoBook/Services/DeviceMediaService.cs) для чтения через провайдер и навигации по уже загруженному каталогу. Окно выбора файла и плоский список сохраняют порядок файлов. Правила открытия локальных и зашифрованных файлов не изменились.

На Galaxy S24 Ultra при открытии второго фото MTP возвращал ошибку «Ресурс занят». Плеер теперь освобождает поток изображения сразу после декодирования. При переключении видео плеер останавливает воспроизведение и закрывает поток до запроса следующего файла.

24.12.2026 в Release на Galaxy S24 Ultra через USB и Windows MTP проверены команды настоящих окон WPF. В обычной папке команда двойного щелчка открыла JPG, затем плеер перешёл ко второму JPG. Из плоского списка команда «Открыть» запустила MP4. Проверены длительность, перемотка и воспроизведение второго MP4. Использовались два тестовых изображения и два тестовых видео без звука с кириллическими именами. После проверки временная папка удалена, отсутствие тестовых папок подтверждено через Windows. Журнал — `artifacts/android-media-final.log`. ADB проверен с имитацией подключения в автотестах.

После исправления прошли 217 из 217 профильных тестов и 1 679 из 1 679 тестов полного прогона Release в 14 процессах. В число тестов входят 11 новых проверок открытия, навигации и освобождения потоков. Журналы — `artifacts/android-media-focused.log` и `artifacts/android-media-full.log`, отчёты TRX — `artifacts/TestResults/android-media-full/`.

### Результаты этапа 3 от 25.12.2026

Ветка `updates`, исходный коммит `6770e28ac6a3757f5277dd11c37eebab138a89e9`, SDK .NET 10.0.405. Перед началом рабочее дерево было чистым. Изменения этапа 3 вошли в коммит `8f0a4f63`.

**Изменения.** [ExplorerArchiveService](CryptoBook/Services/ExplorerArchiveService.cs) зарегистрирован [в Autofac](CryptoBook/Injections/Startup.cs) через `InstancePerLifetimeScope`. Каждый проводник получает отдельные сеансы и список корней. Сервис открывает архив, повторно использует существующий сеанс, запрашивает пароль, ведёт список корней и освобождает ресурсы перед удалением и при закрытии. Общий [ArchiveStorageProvider](CryptoBook/Services/ArchiveStorageProvider.cs) умеет освободить один указанный сеанс владельца, сохранив остальные.

[FileExplorerModel](CryptoBook/Models/FileExplorerModel.cs) направляет переход по локальному пути архива и явное открытие в один последовательный метод `NavigateCoreAsync`. Архивная часть модели на этом этапе связывает корень с родителем в дереве и уведомляет привязки. При удалении исходной папки проводник выходит за пределы удаляемой ветви. [История](CryptoBook/Models/FileExplorerNavigationHistory.cs) исключает закрытые сеансы в обоих направлениях и пропускает уже открытую папку. [ViewModel](CryptoBook/ViewModels/FileExplorerViewModel.cs) отменяет и отключает `OpenArchiveCommand` при закрытии. Имена команд, контракт модели и разметка сохранены.

**Регрессионные проверки**

- [ArchiveExplorerWindowTests](CryptoBook.Tests/ArchiveExplorerWindowTests.cs) воспроизвёл на исходном коде ошибку «Каталог больше не существует» при переходе в `outer.zip!/inner.zip!/`. Вложенный ZIP имеет собственный корень, хотя провайдер у него общий с внешним архивом. Поиск корня теперь останавливается на границе сеанса. Для удаления папки с двумя открытыми архивами проверены переход до удаления, снятие блокировок и удаление временной копии. В этом сценарии имитация корзины переименовывает временную папку. Мониторинг может сохранить объект, поэтому проверяются оба пути.
- В двух окнах WPF один ZIP открыт двойным щелчком и командой. Проверены повторное открытие по пути без дублирования узла, закрытие второго окна и чтение в первом. Проверены отмена ввода пароля без смены папки, повторный ввод пароля, изменение архива, удаление и восстановление тестового ZIP через корзину Windows. Команды вызваны программно, настройки хранились в памяти, ответы на подтверждения задавал тест.
- [ArchiveSnapshotTests](CryptoBook.Tests/ArchiveSnapshotTests.cs) воспроизвёл отмену после создания временной копии, до возврата из окна прогресса. Теперь при отмене из команды или диалога новый сеанс освобождается, внешний ZIP остаётся доступен. Использованы реальные архивы и заглушка прогресса. [FileExplorerNavigationHistoryTests](CryptoBook.Tests/FileExplorerNavigationHistoryTests.cs) проверяет сохранение посторонних записей истории.
- Обновлены [архитектурная проверка](CryptoBook.Tests/FileExplorerArchitectureTests.cs) и ручная сборка зависимостей в [тестах устройств](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs) и [прогресса](CryptoBook.Tests/FileExplorerProgressTests.cs).

**Проверки Release.** Восстановление зависимостей и сборка выполнены с доступом MSBuild к реестру Windows SDK. Сборка прошла без ошибок и предупреждений.

```powershell
dotnet restore CryptoBook/CryptoBook.sln --locked-mode
dotnet build CryptoBook/CryptoBook.sln -c Release --no-restore
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.ArchiveExplorerWindowTests -reporter verbose `
    -result-trx artifacts/TestResults/solid-stage3-windows-recheck.trx
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.ArchiveBrowsingTests -class CryptoBook.Tests.ArchiveUpdatingTests `
    -class CryptoBook.Tests.ArchiveSnapshotTests -class CryptoBook.Tests.FileExplorerDeviceAvailabilityTests `
    -class CryptoBook.Tests.FileExplorerProgressTests -class CryptoBook.Tests.FileExplorerNavigationHistoryTests `
    -class CryptoBook.Tests.FileExplorerSelectionCommandTests -class CryptoBook.Tests.FileExplorerArchitectureTests `
    -reporter verbose -result-trx artifacts/TestResults/solid-stage3-related-recheck.trx
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-stage3-full
git diff --check
```

До изменений прошли 96 из 96 профильных тестов и при отдельном повторе 2 из 2 оконных. При первом запуске одновременно с профильными тестами исходный оконный тест перестал продвигаться во время смены языка. Процесс остановлен, его тестовая папка удалена. Причина зависания не установлена. После переноса прошли 97 из 97 профильных и 3 из 3 оконных тестов. После добавления двух проверок поздней отмены отдельно прошли 4 из 4 тестов `ArchiveSnapshotTests`. Отчёты выборочных запусков — `artifacts/TestResults/solid-stage3-*.trx`, журналы — `artifacts/solid-stage3-*.log`. Воспроизведения ошибок сохранены с суффиксами `regression-before` и `cancel-before`.

**Полный прогон** прошёл с первой попытки при штатном параллелизме xUnit в 8 потоков. По 14 отчётам TRX прошли все 1 683 теста без пропусков, включая четыре новые проверки. Зависание исходного оконного теста не повторилось. Журнал — `artifacts/solid-stage3-full.log`, отчёты — `artifacts/TestResults/solid-stage3-full/`. Проверка `git diff --check` прошла.

**Физическое устройство.** На Samsung Galaxy S24 Ultra через Windows MTP проверено открытие одного ZIP в двух настоящих окнах WPF. Сначала использовался обычный ZIP, затем на итоговой сборке — защищённый паролем. Отмена запроса пароля сохранила папку и выделение на телефоне, временная копия была удалена. При повторном открытии в том же окне не было лишнего запроса пароля или второго узла.

В обоих запусках каждое окно получило свою временную копию только для чтения. После закрытия первого окна второе открыло вложенный ZIP и вернулось через внешний архив в папку телефона. Содержимое вложенного файла и исходного ZIP сверено побайтно. Временные копии и созданные на телефоне папки удалены. Контрольное перечисление через Windows показало ноль тестовых папок до и после проверок.

Команды вызывались программно с настройками в памяти. Проект для этих двух запусков находится локально в `artifacts/solid-stage3-device/`, журналы — `artifacts/solid-stage3-android.log` и `artifacts/solid-stage3-android-password.log`. Эти запуски не входят в 1 683 теста. Физическое отключение кабеля, ADB и ручной проход по интерфейсу не проверялись.

```powershell
dotnet restore artifacts/solid-stage3-device/WpdIntegrationSmoke.csproj --locked-mode
dotnet build artifacts/solid-stage3-device/WpdIntegrationSmoke.csproj -c Release --no-restore
dotnet run --project artifacts/solid-stage3-device/WpdIntegrationSmoke.csproj -c Release --no-build --no-restore
dotnet run --project artifacts/solid-stage3-device/WpdIntegrationSmoke.csproj -c Release --no-build --no-restore -- --password
```

### Результаты этапа 4 от 26.12.2026

Ветка `updates`, исходный коммит `8f0a4f6334c7ee0923fbec8c3762115e56c98d1b`, SDK .NET 10.0.404. Рабочее дерево до начала было чистым. Изменения этапа 4 и этот отчёт оставлены без коммита.

**Изменённые файлы**

- [ExplorerNavigationService](CryptoBook/Services/ExplorerNavigationService.cs) зарегистрирован в [Startup.cs](CryptoBook/Injections/Startup.cs) через `InstancePerLifetimeScope`. Каждый проводник получает свою историю, очередь переходов и подписки на диски, текущую ветвь и документ. Закрытие окна или освобождение области отменяет активный и ожидающие переходы, снимает подписки. [StoragePathDisplayService](CryptoBook/Services/StoragePathDisplayService.cs) учитывает закрытие архива при смене пути.
- [FileExplorerModel](CryptoBook/Models/FileExplorerModel.cs) хранит наблюдаемые свойства и применяет результат перехода через `IExplorerNavigationHost`. Файл `CryptoBook/Models/FileExplorerModel.Archives.cs` удалён. Присоединение корней, выход из закрываемого архива и очистка истории перенесены в сервис навигации. Размер модели сократился с 2 554 строк в двух файлах до 1 960 в одном.
- Из [IFileExplorerModel](CryptoBook/Interfaces/IFileExplorerModel.cs) удалены обработчики и проверки доступности навигационных команд. Методы перехода, открытия архива и обновления с возвратом `Task` сохранены. [FileExplorerViewModel](CryptoBook/ViewModels/FileExplorerViewModel.cs) использует `AsyncRelayCommand` для загрузки окна и команд навигации. Выбор в дереве передаётся в очередь через `RelayCommand`, чтобы следующий щелчок принимался во время загрузки. Имена команд и XAML сохранены.
- [FileExplorerArchitectureTests](CryptoBook.Tests/FileExplorerArchitectureTests.cs) проверяет работу с путями и в новом сервисе. Проверки текста реализации адресной строки заменены вызовами команд. Обновлены [FileExplorerTreeViewInteractionTests](CryptoBook.Tests/FileExplorerTreeViewInteractionTests.cs) и сборка зависимостей [FileExplorerProgressTests](CryptoBook.Tests/FileExplorerProgressTests.cs).

**Проверенные сценарии**

- [ArchiveExplorerWindowTests](CryptoBook.Tests/ArchiveExplorerWindowTests.cs) воспроизвёл на исходной версии переход в корень ZIP при вводе неверного пути внутри него. Теперь проводник проверяет весь адрес, включая вложенные архивы, до смены папки. В историю попадает только загруженная целевая папка. Проверены сохранение текущего узла и истории при ошибках, повторное открытие вложенного ZIP, удаление источника и независимость двух окон.
- Во время переноса проверка быстрого возврата в дереве выявила потерю последнего щелчка. После первого исправления возникла обратная ошибка. При переходе из ZIP в папку назначения запоздалое событие выбора в WPF возвращало проводник в архив. Это проявилось при повторной вставке файла. Сервис теперь различает повторный выбор текущего узла и возврат пользователя в ходе переключения узлов. Оба сценария проверены с управляемой задержкой. В оконном тесте дополнительно проверен путь до и после вставки.
- [FileExplorerOpenWithWindowTests](CryptoBook.Tests/FileExplorerOpenWithWindowTests.cs) проверяет начальный путь `local://` к файлу, обновление доступности команды «Текущий документ», выделение файла в видимом списке и возврат назад. Оконные проверки выполнялись программно в настоящих окнах WPF с временными файлами и настройками в памяти. В тестах архивов использованы программные ответы на диалоги, в сценарии удаления папки — имитация корзины.
- [DriveRefreshTests](CryptoBook.Tests/DriveRefreshTests.cs) проверяет порядок обнаружения дисков и восстановления последней папки на реальной модели. В [FileExplorerDeviceAvailabilityTests](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs) и [заглушке WPD](CryptoBook.Tests/WpdStorageProviderTests.cs) проверены адрес, история, переходы к документу и вверх, недоступная сохранённая папка, отключение, повторное подключение и закрытие окна при задержанном ответе. Для Android дополнительно проверены переход между `Docs` и `docs` и восстановление доступа после авторизации. Транспорт MTP и Android имитировался. Физические устройства, отключение кабеля и ручной проход по интерфейсу не проверялись.

**Проверки Release**

```powershell
dotnet restore CryptoBook/CryptoBook.sln --locked-mode
dotnet build CryptoBook/CryptoBook.sln -c Release --no-restore
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.FileExplorerNavigationHistoryTests -class CryptoBook.Tests.FileExplorerNavigationErrorTests `
    -class CryptoBook.Tests.FileExplorerTreeViewInteractionTests -class CryptoBook.Tests.FileExplorerDeviceAvailabilityTests `
    -class CryptoBook.Tests.DriveRefreshTests -class CryptoBook.Tests.FileExplorerProgressTests `
    -class CryptoBook.Tests.FileExplorerSelectionCommandTests -class CryptoBook.Tests.FileExplorerArchitectureTests `
    -class CryptoBook.Tests.FileExplorerFlatViewTests -class CryptoBook.Tests.ArchiveBrowsingTests `
    -class CryptoBook.Tests.ArchiveSnapshotTests -reporter verbose -result-trx artifacts/TestResults/solid-stage4-focused-final.trx
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.FileExplorerOpenWithWindowTests -reporter verbose -result-trx artifacts/TestResults/solid-stage4-windows.trx
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.ArchiveExplorerWindowTests -reporter verbose -result-trx artifacts/TestResults/solid-stage4-archives.trx
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-stage4-full
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.WorkspaceContentSearchServiceTests -reporter verbose -result-trx artifacts/TestResults/solid-stage4-search.trx
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-stage4-full-recheck
git diff --check
```

Сборка прошла без ошибок и предупреждений. До изменений прошёл 121 из 121 профильного теста. После изменений прошли 128 из 128 профильных, отдельно 4 из 4 оконных тестов проводника и 3 из 3 оконных тестов архивов. Журналы находятся в `artifacts/solid-stage4-*.log`, отчёты в `artifacts/TestResults/solid-stage4-*.trx`. Воспроизведения ошибок сохранены с суффиксами `archive-before`, `queue-before`, `archive-queue` и `archive-diagnostic`.

Первый полный прогон дал 1 689 из 1 690. В [SearchAsync_CancelledRefreshIsRetriedWithoutAnotherChange](CryptoBook.Tests/WorkspaceContentSearchServiceTests.cs#L488) не возникло ожидаемое исключение отмены. Этот сбой уже наблюдался на этапе 1. В отдельном повторе прошли все 20 тестов поиска. Причина нестабильности не установлена. Поиск и его тесты не изменялись. После первого прогона добавлена проверка Android.

**Контрольный полный прогон** прошёл при штатном параллелизме xUnit в 16 потоков. По 14 отчётам TRX прошёл 1 691 тест из 1 691 без пропусков, включая восемь новых проверок этапа 4. Сбой поиска не повторился. Отчёты двух запусков находятся в `artifacts/TestResults/solid-stage4-full/` и `artifacts/TestResults/solid-stage4-full-recheck/`, журналы — в `artifacts/solid-stage4-full.log` и `artifacts/solid-stage4-full-recheck.log`. Проверка `git diff --check` прошла.

### Результаты этапа 5 от 26.12.2026

Ветка `updates`, базовый коммит `1db372ec2436a2f5596f03d3f4593031deaa5311` включает этап 4. Перед началом рабочее дерево было чистым. Изменения этапа 5 и этот отчёт оставлены без коммита. SDK .NET 10.0.404. Проверены 14 отчётов контрольного прогона этапа 4, прошёл 1 691 тест.

**Изменённые файлы**

- [ExplorerFileSecurityService](CryptoBook/Services/ExplorerFileSecurityService.cs) управляет защищёнными копиями, шифрованием, расшифровкой, экспортом и временными файлами. [ExplorerFileSecurityDialogs](CryptoBook/Services/ExplorerFileSecurityDialogs.cs) отвечает за режим, выбор папки и имени, подтверждения и сообщения о результатах. [Startup.cs](CryptoBook/Injections/Startup.cs) создаёт оба компонента на область жизни окна. Общие `FileSecurityService` и `DecryptionExportService`, кодеки и формат файлов сохранены.
- [FileExplorerModel](CryptoBook/Models/FileExplorerModel.cs) предоставляет состояние окна, корни и ожидаемое обновление через [IExplorerOperationHost](CryptoBook/Interfaces/IExplorerOperationHost.cs). Модель сократилась с 1 960 до 1 082 строк, конструктор с 25 до 20 параметров. Из [IFileExplorerModel](CryptoBook/Interfaces/IFileExplorerModel.cs) удалены восемь методов команд и проверок доступности.
- [FileExplorerViewModel](CryptoBook/ViewModels/FileExplorerViewModel.cs) использует `AsyncRelayCommand` для `EncryptingKeyCommand`, `CreateProtectedCopyCommand`, `EncryptCommand` и `DecryptCommand`. Сохранены привязки XAML и обработка предпросмотра. Доступность обновляется при изменении выделения, ключа и состояния каталога. При закрытии команды отменяются.
- Обновлены [FileExplorerArchitectureTests](CryptoBook.Tests/FileExplorerArchitectureTests.cs), [FileExplorerDeviceAvailabilityTests](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs) и [FileExplorerProgressTests](CryptoBook.Tests/FileExplorerProgressTests.cs). Добавлены [ExplorerFileSecurityTests](CryptoBook.Tests/ExplorerFileSecurityTests.cs).

**Проверенные сценарии**

- В командах проводника проверены одиночная и пакетная обработка, защищённая копия рядом с исходником, экспорт в другую папку, замена и отказ от неё, отдельное подтверждение потери форматирования при экспорте TXT. Использованы реальные файловые сервисы, шифрование и временные файлы со случайными тестовыми данными. Содержимое сверялось побайтно. Ключи и содержимое файлов в отчёты не выводились.
- Воспроизведена потеря защищённого исходника при выборе «Сохранить копию» для зашифрованного на месте `draft.bin`. Введённое имя `draft.txt` после восстановления расширения снова давало `draft.bin`. Теперь после подстановки расширения проводник сравнивает расположения через провайдер и при совпадении повторно запрашивает имя. Тест до исправления упал при сравнении байтов исходника, после исправления сохранились и исходник, и отдельная копия. Отчёт до исправления — `artifacts/TestResults/solid-stage5-source-before.trx`.
- Сервис получает `PreparedDecryption` внутри операции, поэтому освобождает его даже при отмене или исключении во время закрытия прогресса. Проверены обе формы поздней отмены и отказ от ввода имени после расшифровки во временный каталог. Очистка оставшихся после завершения процессов папок использует существующий метод `DecryptionExportService.CleanupOrphanedDirectories`.
- В тестах прогресса имитировались исключение и отмена после переименования 75 из 200 тестовых файлов. Проверены дерево и плоский список до закрытия прогресса. Закрытие проводника во время защищённого копирования отменяет операцию без итогового диалога. Проверены две области Autofac, смена доступности команд при вводе ключа и изменении прав. Для MTP с доступом только на чтение проверен экспорт без удаления файла на устройстве.
- Проверки команд выполнялись программно на диспетчере WPF. Выбор назначения, ответы на диалоги, прогресс и транспорт MTP имитировались, настройки хранились в памяти. Физические устройства, ручной проход по интерфейсу и системный диалог сохранения зашифрованного файла не проверялись.

**Проверки Release**

```powershell
dotnet restore CryptoBook/CryptoBook.sln --locked-mode
dotnet build CryptoBook/CryptoBook.sln -c Release --no-restore
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.FileSecurityServiceBatchTests -class CryptoBook.Tests.PortableFileSecurityTests `
    -class CryptoBook.Tests.DecryptionExportServiceTests -class CryptoBook.Tests.FileExplorerProgressTests `
    -class CryptoBook.Tests.FileExplorerSelectionCommandTests -class CryptoBook.Tests.FileExplorerDeviceAvailabilityTests `
    -class CryptoBook.Tests.FileExplorerArchitectureTests -class CryptoBook.Tests.AsyncRelayCommandTests `
    -class CryptoBook.Tests.ExplorerFileSecurityTests -class CryptoBook.Tests.TemporaryDirectoryCleanupTests `
    -class CryptoBook.Tests.FileExplorerCollectionPerformanceTests -reporter verbose `
    -result-trx artifacts/TestResults/solid-stage5-focused-recheck.trx
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-stage5-full
git diff --check
```

Восстановление зависимостей и сборка выполнены с доступом MSBuild к Windows SDK вне песочницы. Итоговая сборка прошла без ошибок и предупреждений. До переноса и сразу после него прошли все 114 тестов первых восьми классов. В первом запуске новых тестов одна проверка очистки ожидала существования папки, хотя пакетная операция её не создавала. Тест теперь создаёт пустую папку заранее. В итоговом профильном прогоне прошли 147 из 147 тестов. Журналы находятся в `artifacts/solid-stage5-*.log`, отчёты выборочных запусков — в `artifacts/TestResults/solid-stage5-*.trx`.

**Полный прогон** прошёл с первой попытки при штатном параллелизме xUnit в 16 потоков. По 14 отчётам TRX прошли 1 702 теста из 1 702 без пропусков, включая 11 новых проверок этапа 5. Журнал — `artifacts/solid-stage5-full.log`, отчёты — `artifacts/TestResults/solid-stage5-full/`. Проверка `git diff --check` прошла.

**Дополнительная проверка в Visual Studio 2026.** После этапа 5 при обычной сборке Debug в открытой IDE возникли 46 ошибок `CS2001`. Компилятор не нашёл сгенерированные WPF-файлы `*.g.cs` в `CryptoBook/obj/Debug/`. Полная пересборка восстановила все 46 файлов. Причину их первоначального отсутствия установить не удалось. При повторном запуске сборки из того же окна IDE прошли все четыре проекта. Отдельное предупреждение `MSB3270` устранено настройкой `PlatformTarget=x64` в [CryptoBook.Tests.csproj](CryptoBook.Tests/CryptoBook.Tests.csproj). Архитектура DLL приложения и тестов проверена в Debug и Release.

После настройки x64 в открытой Visual Studio выполнены «Перестроить решение» и «Собрать решение» для Debug. В обоих случаях список ошибок пуст. Журналы исходного сбоя и проверок — `artifacts/solid-stage5-ide-*.log`. Release пересобран через MSBuild из Visual Studio с параметрами `/restore /t:Rebuild /p:Configuration=Release /p:RestoreLockedMode=true /warnaserror`. Журнал — `artifacts/solid-stage5-vs-Release-x64.log`.

При первом полном прогоне после настройки x64 прошёл 1 701 тест из 1 702. Снова проявился отмеченный на этапе 4 сбой `SearchAsync_CancelledRefreshIsRetriedWithoutAnotherChange`. Отдельно прошли все 20 тестов поиска. Повторный запуск `./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-stage5-full-x64-recheck` дал 1 702 из 1 702 без пропусков в 14 процессах. Поиск и его тесты не изменялись. Журналы — `artifacts/solid-stage5-full-x64.log`, `artifacts/solid-stage5-search-x64.log` и `artifacts/solid-stage5-full-x64-recheck.log`. После полного прогона ещё раз проверена сборка Debug из IDE, в списке ошибок 0 записей.

### Результаты этапа 6 от 26.12.2026

Ветка `updates`, базовый коммит `aef4781299beddba37153bf1fe8bc4d5810b237d` включает этап 5. Перед началом рабочее дерево было чистым. Изменения этапа 6 и отчёт вошли в коммит `31eaa02a`. SDK .NET 10.0.404. Сверены 14 отчётов контрольного прогона этапа 5, прошли все 1 702 теста.

**Изменённые файлы**

- [ExplorerFileOperationService](CryptoBook/Services/ExplorerFileOperationService.cs) обслуживает файловый и текстовый буферы, вставку, перемещение, перетаскивание, удаление и восстановление. Перед локальным удалением он передаёт координатору вызов освобождения архивов через сервис навигации. Сохранены отдельные подтверждения для архивов, устройств и локальных файлов. [IFileClipboardService](CryptoBook/Interfaces/IFileClipboardService.cs) и [FileClipboardService](CryptoBook/Services/FileClipboardService.cs) позволяют очистить после переноса только тот снимок, с которого началась вставка.
- [ExplorerItemEditService](CryptoBook/Services/ExplorerItemEditService.cs) открывает диалог нового файла, создаёт папки, выполняет и отменяет переименование. Для папок и переименования сохранены `IFileManagerService` и операции архивов. [FileNameValidation](CryptoBook/Services/FileNameValidation.cs) содержит общую проверку зарезервированных имён. [ExplorerDocumentLinkService](CryptoBook/Services/ExplorerDocumentLinkService.cs) обновляет ссылки открытого, закреплённых и недавних документов после переименования и восстановления. [Startup.cs](CryptoBook/Injections/Startup.cs) создаёт три новых сервиса отдельно для каждого проводника.
- В [FileExplorerModel](CryptoBook/Models/FileExplorerModel.cs) осталось 508 строк вместо 1 082, конструктор сократился с 20 до 11 параметров. Из [IFileExplorerModel](CryptoBook/Interfaces/IFileExplorerModel.cs) убраны 13 методов команд и 7 проверок доступности. Модель сообщает об изменении `HasPendingRecovery`, наличие журнала проверяет [ExplorerRefreshService](CryptoBook/Services/ExplorerRefreshService.cs). [FileExplorerViewModel](CryptoBook/ViewModels/FileExplorerViewModel.cs) создаёт асинхронные команды с обработкой ошибок и отменой при закрытии. Копирование, вырезание и открытие диалога нового файла остались синхронными. Имена команд и XAML сохранены.
- [FileOperationCoordinator](CryptoBook/Services/FileOperationCoordinator.cs) остался общим с медиаплеером, сигнатуры `IFileOperationCoordinator` и журнал локальных операций не менялись. [FileOperationBatchResult](CryptoBook/DTO/FileOperationBatchResult.cs) отдельно возвращает ошибку обновления представления. [PinnedDocumentService](CryptoBook/Services/PinnedDocumentService.cs) и [RecentDocumentService](CryptoBook/Services/RecentDocumentService.cs) при пакетном обновлении проверяют, какая из исходных ссылок действительно присутствует в списке.
- Добавлены [ExplorerFileOperationTests](CryptoBook.Tests/ExplorerFileOperationTests.cs), расширены [FileOperationCoordinatorTests](CryptoBook.Tests/FileOperationCoordinatorTests.cs) и [FileExplorerArchitectureTests](CryptoBook.Tests/FileExplorerArchitectureTests.cs). Обновлены [FileExplorerCollectionPerformanceTests](CryptoBook.Tests/FileExplorerCollectionPerformanceTests.cs), [FileExplorerDeviceAvailabilityTests](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs) и [FileExplorerProgressTests](CryptoBook.Tests/FileExplorerProgressTests.cs). Две последние группы теперь создают модель напрямую. В [ArchiveExplorerWindowTests](CryptoBook.Tests/ArchiveExplorerWindowTests.cs) добавлено ожидание завершения команд.

**Исправления и проверки на временных данных**

- После успешного локального переноса исключение из обновления списка прерывало возврат результата. Исходный сбой воспроизведён в `artifacts/TestResults/solid-stage6-refresh-before.trx`. Теперь проверены фактическое содержимое, число завершённых операций, очистка буфера вырезания и отдельное предупреждение об обновлении. При удалении сбой обновления списка больше не мешает передать результат обработчику медиаплеера до закрытия прогресса.
- При восстановлении журнал сопоставляет временные имена с исходными. Если в быстром доступе оставалась ссылка на исходное имя, обработка отсутствующей временной ссылки могла её удалить. Воспроизведение — `artifacts/TestResults/solid-stage6-links-before.trx`. Проверены сохранение исходных ссылок, перенос ссылок с временного имени, отказ от восстановления, занятое имя без перезаписи и повторное восстановление. Сбой имитировался закрытием журнала без завершения операции. При блокировке файла закреплений переименование сохраняется, обновляются открытый документ и недавние документы, выводится предупреждение.
- Проверены конфликт имён при вставке с отменой и сохранением обоих файлов, выбор папки и отказ от него, запрет переноса в себя и в подкаталог, закрытие во время выбора назначения, создание папки, недопустимые и занятые имена, сохранение и смена расширения, отмена редактирования и изоляция двух окон. При имитации неизвестной ёмкости корзины отказ от безвозвратного удаления сохраняет источник. В тесте частичной отмены удалено 75 из 200 файлов, оставшиеся 125 сверены с деревом и плоским списком.
- Первый оконный прогон архивов дал 2 из 3. После закрытия окна прогресса проверка повторной вставки успевала опросить ещё выполняющуюся команду. После перехода на `await ExecuteAsync` прошли 3 из 3, включая диалог конфликта и повторную вставку. Отчёты — `artifacts/TestResults/solid-stage6-archives.trx` и `artifacts/TestResults/solid-stage6-archives-await.trx`. Отдельно прошли все 4 теста [FileExplorerOpenWithWindowTests](CryptoBook.Tests/FileExplorerOpenWithWindowTests.cs) в `artifacts/TestResults/solid-stage6-windows.trx`.
- Оконные тесты программно открывали WPF-окна. Тестовый ZIP удалялся через корзину Windows, затем восстанавливался и открывался заново. В новых тестах команд использованы временные файлы и JSON-хранилища, настройки в памяти, имитация дисков, мониторинга, диалогов, текстового буфера и прогресса. Android и MTP проверялись с имитацией транспорта. Физические устройства, ручное перетаскивание мышью и ручной проход по интерфейсу не проверялись.

**Проверки Release**

```powershell
dotnet restore CryptoBook/CryptoBook.sln --locked-mode
dotnet build CryptoBook/CryptoBook.sln -c Release --no-restore
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.FileOperationCoordinatorTests -class CryptoBook.Tests.LocalOperationRecoveryTests `
    -class CryptoBook.Tests.DeviceFileReplacementTests -class CryptoBook.Tests.BatchRenameDocumentLinksTests `
    -class CryptoBook.Tests.FileExplorerProgressTests -class CryptoBook.Tests.FileExplorerDeviceAvailabilityTests `
    -class CryptoBook.Tests.FileExplorerSelectionCommandTests -class CryptoBook.Tests.FileExplorerArchitectureTests `
    -class CryptoBook.Tests.MediaPlayerDeletionTests -class CryptoBook.Tests.FileExplorerCollectionPerformanceTests `
    -class CryptoBook.Tests.AsyncRelayCommandTests -class CryptoBook.Tests.ExplorerFileOperationTests `
    -class CryptoBook.Tests.PinnedDocumentTests -class CryptoBook.Tests.RecentDocumentTests `
    -class CryptoBook.Tests.WindowsRecycleBinTests -class CryptoBook.Tests.BatchRenameTests `
    -class CryptoBook.Tests.MediaPlayerModelTests -class CryptoBook.Tests.ExplorerFileSecurityTests `
    -reporter verbose -result-trx artifacts/TestResults/solid-stage6-focused-final.trx
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-stage6-full
git diff --check
```

Восстановление зависимостей и сборка выполнены с доступом к Windows SDK вне песочницы. Исходная и итоговая сборки прошли без ошибок и предупреждений. До изменений прошли 173 из 173 тестов первых 11 классов. Итоговый профильный прогон дал 273 из 273. При выделении 1 001 строки десять опросов команд и копирование в буфер не добавили вызовов `GetComparisonKey` и `GetParent`. Для 10 000 элементов добавление и синхронизация дали по одному `Reset`, 10 000 и 35 000 вычислений ключа соответственно. Журналы находятся в `artifacts/solid-stage6-*.log`, профильные отчёты — в `artifacts/TestResults/solid-stage6-*.trx`.

**Полный прогон** прошёл с первой попытки при штатном параллелизме xUnit в 16 потоков. В 14 отчётах TRX прошли все 1 715 тестов без пропусков. Сравнение имён тестов с контрольным запуском этапа 5 подтвердило сохранение всех 1 702 проверок и добавление 13 новых. Журнал — `artifacts/solid-stage6-full.log`, отчёты — `artifacts/TestResults/solid-stage6-full/`. Проверка `git diff --check` прошла.

### Результаты этапа 7 от 27.12.2026

Ветка `updates`, базовый коммит `31eaa02a2b9316c8e8cb0d2eb20ae2f881f0550b`, SDK .NET 10.0.404. До начала рабочее дерево было чистым. Сверены 14 отчётов этапа 6, прошли все 1 715 тестов. Изменения этапа 7 и этот отчёт оставлены без коммита.

**Изменённые файлы**

- Из [FileExplorerModel](CryptoBook/Models/FileExplorerModel.cs) и [IFileExplorerModel](CryptoBook/Interfaces/IFileExplorerModel.cs) убраны пять обработчиков `async void`, обработчики выбора строки и размера окна, проверки доступности, промежуточные вызовы навигации и дублирующий список путей. Модель сократилась с 508 до 291 строки, конструктор с 11 до 8 параметров. Методы `IModel` и настройки окна сохранены.
- [FileExplorerViewModel](CryptoBook/ViewModels/FileExplorerViewModel.cs#L574) создаёт одну асинхронную команду для кнопки «Открыть», контекстного меню и двойного щелчка. Команды «Открыть с помощью», показа в системном проводнике, свойств, открытия архива и сортировки используют общую обработку ошибок, обновление доступности и отмену. Для дерева сохранена очередь навигации. При быстром выборе файлов каждый запрос доходит до предпросмотра, который отменяет предыдущую загрузку. При закрытии окна предпросмотр очищается.
- [ExplorerItemOpenService](CryptoBook/Services/ExplorerItemOpenService.cs) зарегистрирован в [Startup.cs](CryptoBook/Injections/Startup.cs) через `InstancePerLifetimeScope`. Для файлов используются `IWorkspaceFileOpenService.OpenAsync` и `OpenWithAsync`, для папок и архивов — сервис навигации. Снимок для плеера формируется при открытии или выборе файла. Открытие документа внутри архива сохраняет окно проводника.
- [ExplorerSelectionService](CryptoBook/Services/ExplorerSelectionService.cs) исключает открытие редактируемой строки. В [FileExplorer.xaml](CryptoBook/Views/FileExplorer.xaml#L54) клавиша Enter для переименования привязана к полю имени, Escape передаёт выбранную строку. Имена команд WPF сохранены. [ContainerSystemItem](CryptoBook/DTO/ContainerSystemItem.cs#L281) проверяет отмену после ожидания диспетчера и перед заменой отсортированной коллекции.

**Проверенные сценарии**

- На исходной реализации пять новых проверок воспроизвели повторные вызовы открытия, повторное закрытие окна или вывод ошибки при позднем ответе и продолжение предпросмотра после закрытия. Отчёт — `artifacts/TestResults/solid-stage7-regression-before.trx`. [FileExplorerArchitectureTests](CryptoBook.Tests/FileExplorerArchitectureTests.cs) проверяет отказ, ошибку и успех открытия, выбор файла и папки, повторный выбор для плеера и отмену при закрытии. Проверка повторного выбора по тексту исходника заменена вызовами команд.
- [FileExplorerOpenWithWindowTests](CryptoBook.Tests/FileExplorerOpenWithWindowTests.cs) воспроизвёл перехват Enter привязкой переименования при обычном выборе файла. Отчёт — `artifacts/TestResults/solid-stage7-keyboard-before.trx`. После исправления проверены кнопка по умолчанию, Enter, двойной щелчок, контекстное меню, отмена и сохранение нового имени временного файла, независимость двух окон. [ArchiveExplorerWindowTests](CryptoBook.Tests/ArchiveExplorerWindowTests.cs) и [BatchRenameWindowTests](CryptoBook.Tests/BatchRenameWindowTests.cs) используют навигацию напрямую.
- [FileExplorerSelectionCommandTests](CryptoBook.Tests/FileExplorerSelectionCommandTests.cs) проверяет кнопки при изменении прав и редактировании, обратный порядок ответов предпросмотра и закрытие до выполнения сортировки. [ExplorerFileSecurityTests](CryptoBook.Tests/ExplorerFileSecurityTests.cs) и [FileExplorerDeviceAvailabilityTests](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs) проверяют кнопки после ввода ключа, отключения устройства и повторного подключения. Проверены быстрый возврат в дереве и передача каталога MTP без повторного чтения устройства.
- [FileExplorerFlatViewTests](CryptoBook.Tests/FileExplorerFlatViewTests.cs) и [FileExplorerProgressTests](CryptoBook.Tests/FileExplorerProgressTests.cs) сверяют состав каталога для плеера, в том числе после обновления и частичного удаления. В первом прогоне двух проверок тестовые файлы не имели права `OpenExternally`, поэтому команда не выполнялась. Исправлены права тестовых элементов. Рабочие правила доступа сохранены.
- Оконные тесты программно открывали окна WPF, вызывали команды и события ввода на временных данных. Использованы настройки в памяти, имитация ответов диалогов, задержек, запуска внешних приложений и транспорта Android/MTP. Ручной проход по интерфейсу, физические устройства и отключение кабеля не проверялись.

**Проверки Release**

```powershell
dotnet restore CryptoBook/CryptoBook.sln --locked-mode
dotnet build CryptoBook/CryptoBook.sln -c Release --no-restore
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.AsyncRelayCommandTests -class CryptoBook.Tests.WorkspaceFileOpenServiceTests `
    -class CryptoBook.Tests.FileExplorerArchitectureTests -class CryptoBook.Tests.FileExplorerDeviceAvailabilityTests `
    -class CryptoBook.Tests.FileExplorerSelectionCommandTests -class CryptoBook.Tests.FileExplorerTreeViewInteractionTests `
    -class CryptoBook.Tests.FileExplorerProgressTests -class CryptoBook.Tests.FileExplorerFlatViewTests `
    -class CryptoBook.Tests.ExplorerFileSecurityTests -class CryptoBook.Tests.ExplorerFileOperationTests `
    -class CryptoBook.Tests.FileExplorerCollectionPerformanceTests -class CryptoBook.Tests.FilePreviewViewModelTests `
    -reporter verbose -result-trx artifacts/TestResults/solid-stage7-focused.trx
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.FileExplorerOpenWithWindowTests -reporter verbose `
    -result-trx artifacts/TestResults/solid-stage7-windows.trx
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-stage7-full
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.WorkspaceContentSearchServiceTests -reporter verbose `
    -result-trx artifacts/TestResults/solid-stage7-search.trx
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-stage7-full-recheck
git diff --check
```

Восстановление зависимостей и сборки выполнены с доступом MSBuild к Windows SDK вне песочницы. Исходная и итоговая сборки прошли без ошибок и предупреждений. До изменений прошли 154 профильных и 4 оконных теста. После изменений прошли 163 из 163 и 6 из 6 соответственно. Журналы находятся в `artifacts/solid-stage7-*.log`, отчёты выборочных запусков — в `artifacts/TestResults/solid-stage7-*.trx`.

Для 1 001 выделенной строки десять опросов команд и копирование дали ноль дополнительных вызовов `GetComparisonKey` и `GetParent`. Для 10 000 элементов добавление и синхронизация дали по одному `Reset`, 10 000 и 35 000 вычислений ключа соответственно.

**Первый полный прогон** дал 1 725 из 1 726. Все проверки проводника прошли. В [SearchAsync_TruncatesOnlyAfterAnExtraActualMatch](CryptoBook.Tests/WorkspaceContentSearchServiceTests.cs#L132) второй поиск сразу после создания файла вернул `IsTruncated == false`. Этот сбой уже наблюдался на этапе 1. В отдельном запуске прошли все 20 тестов поиска. На этом этапе поиск и его тесты не изменялись. Результаты отдельного расследования приведены ниже. Журналы — `artifacts/solid-stage7-full.log` и `artifacts/solid-stage7-search.log`, отчёты — `artifacts/TestResults/solid-stage7-full/` и `artifacts/TestResults/solid-stage7-search.trx`.

**Контрольный полный прогон** прошёл при штатном параллелизме xUnit в 16 потоков. По 14 отчётам TRX прошли все 1 726 тестов без пропусков. Списки тестов обоих запусков совпали. По сравнению с этапом 6 сохранены все 1 715 имён тестов и добавлено 11 новых проверок. Журнал — `artifacts/solid-stage7-full-recheck.log`, отчёты — `artifacts/TestResults/solid-stage7-full-recheck/`. Проверка `git diff --check` прошла.

### Исправление поиска после этапа 7 от 27.12.2026

При параллельной записи в 16 тестовых папок удалось воспроизвести задержку уведомлений Windows. Поиск успевал прочитать старый индекс до доставки сигнала. При создании второго подходящего файла это объясняет `IsTruncated == false`. При перезаписи файла поиск мог пропустить сверку, во время которой тест запрашивал отмену. В одном прогоне из 19 200 изменений получено 140 устаревших ответов. В 44 случаях сигнал уже был виден сразу после возврата ответа. Журнал — `artifacts/search-notification-signal-before.log`.

[WorkspaceSearchIndex](CryptoBook/Services/WorkspaceSearchIndex.cs#L85) теперь учитывает время изменения корневой папки и повторно проверяет [сигнал Windows](CryptoBook/Services/WorkspaceChangeNotification.cs) после чтения кеша. Если сигнал пришёл во время чтения, поиск сверяет индекс и заново получает результат. На один запрос приходится не более одной сверки. Для неизменившейся папки сохранён минутный интервал без повторного обхода дерева.

В [тестах поиска](CryptoBook.Tests/WorkspaceContentSearchServiceTests.cs) проверка лимита выдачи переводит тестовые часы на минуту. Проверка отмены получает один управляемый сигнал и требует повторной сверки при неизменных часах и метке папки. Отдельные тесты воспроизводят изменение метки до уведомления и приход сигнала во время чтения кеша. До соответствующих правок оба теста пропускали новый файл `z.txt`. Проверка реальных уведомлений о вложенных файлах сохранена.

**Ограничение** сохраняется, если время изменения папки осталось прежним, а Windows прислала сигнал уже после ответа. В контрольном прогоне из 19 200 операций поиск сразу обнаружил все 4 800 новых файлов. После 12 удалений и 39 перезаписей первый ответ был устаревшим. При последующих запросах все изменения появились без дополнительной записи. Это результат одного нагрузочного прогона, журнал — `artifacts/search-notification-stamp-after.log`. При отсутствии сигнала остаётся [сверка через минуту](docs/help/content/ru-RU/search.workspace.md#L28).

**Проверки после исправления**. Сборка Release прошла без ошибок и предупреждений, прошли все 30 профильных тестов. Две серии по 10 запусков `WorkspaceContentSearchServiceTests` дали 440 из 440. Во второй серии метка папки в тестах уведомления и отмены зафиксирована явно. Штатный замер на 1 000 документах дал 4,61 мс на повторный запрос. Короткий запрос вернул 200 из 1 000 совпадений с `IsTruncated == true`. Журнал — `artifacts/search-fix-performance.log`.

Оба полных запуска `./tools/Run-ReleaseTests.ps1` прошли без пропусков, по 1 728 из 1 728. Списки тестов совпали. Сохранены все проверки этапа 7 и добавлены две проверки поиска. Отчёты — `artifacts/TestResults/search-fix-full/` и `artifacts/TestResults/search-fix-full-recheck/`. Проверка `git diff --check` прошла.

### Результаты этапа 8 от 27.12.2026

Ветка `updates`, базовый коммит `d9d35844d6350ca2a89f832c93af66981339a6f1`, SDK .NET 10.0.404. Рабочее дерево перед началом было чистым. Изменения этапа 8 и отчёт оставлены без коммита.

**Изменения в приложении**

- [FileExplorerModel](CryptoBook/Models/FileExplorerModel.cs) и [IFileExplorerModel](CryptoBook/Interfaces/IFileExplorerModel.cs) сохраняют наследование от `IModel`, `IWindowWithId` и `IWindowOptions`. В конструкторе остались источник дисков, сервисы выделения и архивов, менеджер окон. Навигация передаёт готовый отображаемый путь. Ввод адреса не меняет его до успешного перехода. Повторный `Loaded` не сбрасывает состояние. Окно до первой загрузки и после закрытия не перезаписывает настройки.
- [ExplorerNavigationService](CryptoBook/Services/ExplorerNavigationService.cs) получает состояние из [IExplorerNavigationHost](CryptoBook/Interfaces/IExplorerNavigationHost.cs) через конструктор. При закрытии общий для окна токен отменяет переходы и обновления, снимаются подписки на диски, документ, текущий корень и соседние каталоги. Запрос закрытия можно отменить без потери истории и навигации.
- [ExplorerViewSynchronizationService](CryptoBook/Services/ExplorerViewSynchronizationService.cs) реализует `IExplorerOperationHost` и зарегистрирован в [Startup.cs](CryptoBook/Injections/Startup.cs) на область окна. После частично выполненной операции обновляются затронутые папки, доступность восстановления и список. Ожидание отрисовки прерывает закрытие данного окна. Убрана повторная проверка журнала при переходе в уже загруженную текущую папку.
- [FileExplorerViewModel](CryptoBook/ViewModels/FileExplorerViewModel.cs) создаёт собственное представление коллекции для фильтра. [ExplorerTreeState](CryptoBook/Services/ExplorerTreeState.cs), [FileExplorerTreeNodeConverter](CryptoBook/Converters/FileExplorerTreeNodeConverter.cs) и [FileExplorer.xaml](CryptoBook/Views/FileExplorer.xaml) отделяют выбор и раскрытие ветвей от общих объектов каталогов. Мониторинг остаётся активным, пока каталог выбран или раскрыт хотя бы в одном окне. Имена команд WPF сохранены.
- Освобождение области Autofac выполняет очистку ViewModel, даже если событие `Closed` не поступило. [FavoriteDirectoriesViewModel](CryptoBook/ViewModels/FavoriteDirectoriesViewModel.cs) получает токен загрузки проводника и проверяет его до подписки на избранное после асинхронного чтения.

**Регрессионные проверки**

- [FileExplorerOpenWithWindowTests](CryptoBook.Tests/FileExplorerOpenWithWindowTests.cs) воспроизвёл остановку навигации при отмене закрытия и общий фильтр в двух окнах. После разделения фильтров обнаружились общий выбор папки и сворачивание дерева соседнего окна. При промежуточной правке без привязки выделения проверка архива теряла текущую папку при смене темы. В итоговом варианте строка привязана к состоянию ветви конкретного окна. Проверены повторное открытие после перезагрузки настроек, переход по адресу и через дерево, «Свернуть всё», закрытие во время отрисовки и поздний ответ избранного. До исправления после закрытия возникала одна новая подписка на избранное.
- [FileExplorerArchitectureTests](CryptoBook.Tests/FileExplorerArchitectureTests.cs) проверяет роли сервисов в Autofac, запрет записи настроек незагруженного и закрытого окна, сохранение ширины и развёрнутого состояния. [FileExplorerSelectionCommandTests](CryptoBook.Tests/FileExplorerSelectionCommandTests.cs) проверяет отписку от строк и отмену предпросмотра при освобождении области. [FileExplorerCollectionPerformanceTests](CryptoBook.Tests/FileExplorerCollectionPerformanceTests.cs) проверяет один запуск мониторинга для двух окон и одну остановку после закрытия последнего.
- В [FileExplorerProgressTests](CryptoBook.Tests/FileExplorerProgressTests.cs) и [FileExplorerDeviceAvailabilityTests](CryptoBook.Tests/FileExplorerDeviceAvailabilityTests.cs) обновлена ручная сборка зависимостей. [ExplorerFileOperationTests](CryptoBook.Tests/ExplorerFileOperationTests.cs) воспроизводит сбой обновления и смену буфера через новый сервис синхронизации.
- Отчёты воспроизведения находятся в `artifacts/TestResults/solid-stage8-windows-before.trx`, `solid-stage8-windows-1.trx`, `solid-stage8-windows-2.trx`, `solid-stage8-archives-1.trx`, `solid-stage8-favorites-before.trx` и `solid-stage8-windows-5.trx` в том же каталоге.

**Сравнение с исходным состоянием**

| Показатель | Исходный замер | После этапа 8 |
|---|---:|---:|
| Строк в модели с учётом архивной части | 2 873 | 193 |
| Параметров конструктора модели | 21 | 4 |
| Методов команд `async void` в модели | 26 | 0 |
| Строк в FileExplorerViewModel | 1 094 | 1 284 |
| Пройдено тестов в полном Release-прогоне | 1 651 | 1 736 |
| Выделение 1 001 строки, `GetComparisonKey` / `GetParent` | 1 005 / 1 004 | 1 005 / 1 004 |
| Десять опросов команд, те же вызовы | 0 / 0 | 0 / 0 |
| Копирование с учётом буфера, те же вызовы | 1 / 0 | 0 / 0 |
| Изменение родителя и прав, те же вызовы | 0 / 0 | 0 / 0 |
| Добавление 10 000 объектов, ключи / события | 10 000 / 1 `Reset` | 10 000 / 1 `Reset` |
| Синхронизация 10 000 объектов, ключи / события | 45 000 / 1 `Reset` | 35 000 / 1 `Reset` |

Размеры исходных файлов проверены по `2aba6d3b`. На этапе 8 модель сократилась с 291 до 193 строк, конструктор с 8 до 4 параметров, ViewModel с 1 289 до 1 284 строк. Прикладных файловых операций в модели нет. Счётчики вызовов и событий совпали с этапом 7. Снижение числа вычислений ключей относится к более ранним этапам.

**Проверки Release**

```powershell
dotnet restore CryptoBook/CryptoBook.sln --locked-mode
dotnet build CryptoBook/CryptoBook.sln -c Release --no-restore
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-stage8-full
dotnet build CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-restore
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.WindowLayoutDefaultsTests -class CryptoBook.Tests.FileExplorerArchitectureTests `
    -class CryptoBook.Tests.FileExplorerProgressTests -class CryptoBook.Tests.FileExplorerSelectionCommandTests `
    -class CryptoBook.Tests.FileExplorerCollectionPerformanceTests -class CryptoBook.Tests.FileExplorerDeviceAvailabilityTests `
    -class CryptoBook.Tests.FileExplorerNavigationErrorTests -class CryptoBook.Tests.FileExplorerNavigationHistoryTests `
    -class CryptoBook.Tests.FileExplorerFlatViewTests -class CryptoBook.Tests.FileExplorerTreeViewInteractionTests `
    -class CryptoBook.Tests.ExplorerFileOperationTests -class CryptoBook.Tests.ExplorerFileSecurityTests `
    -class CryptoBook.Tests.DriveRefreshTests -class CryptoBook.Tests.AsyncRelayCommandTests `
    -class CryptoBook.Tests.FavoriteDirectoryTests -reporter verbose -result-trx artifacts/TestResults/solid-stage8-focused.trx
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.FileExplorerOpenWithWindowTests -reporter verbose -result-trx artifacts/TestResults/solid-stage8-windows.trx
dotnet run --project CryptoBook.Tests/CryptoBook.Tests.csproj -c Release --no-build --no-restore -- `
    -class CryptoBook.Tests.ArchiveExplorerWindowTests -reporter verbose -result-trx artifacts/TestResults/solid-stage8-archives.trx
git diff --check
```

Зависимости восстановлены в режиме `--locked-mode`. Исходная и итоговая сборки решения с доступом MSBuild к Windows SDK вне песочницы прошли без ошибок и предупреждений. Журналы — `artifacts/solid-stage8-restore.log`, `artifacts/solid-stage8-before.log`, `artifacts/solid-stage8-full-build.log`.

**Полный прогон** прошёл с первой попытки при штатном параллелизме xUnit в 16 потоков. По 14 отчётам TRX прошли все 1 736 тестов без пропусков, включая 11 проверок `WindowLayoutDefaultsTests`. Сравнение с `artifacts/TestResults/search-fix-full-recheck/` подтвердило сохранение всех 1 728 проверок и добавление восьми новых. Отчёты — `artifacts/TestResults/solid-stage8-full/`, журнал с замерами — `artifacts/solid-stage8-full.log`.

**Повторные проверки** прошли в отдельных процессах. В `artifacts/TestResults/solid-stage8-focused.trx` прошли 178 из 178 профильных тестов, в `solid-stage8-windows.trx` — 11 из 11 оконных, в `solid-stage8-archives.trx` — 3 из 3 архивных. Замеры совпали с полным прогоном. Проверка `git diff --check` прошла. Новые файлы дополнительно проверены через `git diff --no-index --check`.

**Условия проверки и ограничения**

В автотестах окна WPF открывались программно. Проверки проводника использовали временные каталоги и архивы, настройки в памяти, имитацию задержек, диалогов, мониторинга и транспорта Android/MTP. Отдельно проверялись реальные команды и привязки WPF, перезагрузка настроек через `Settings.Reload()`, работа с локальными файлами и архивами.

#### Проверка интерфейса и физического устройства от 27.12.2026

На Samsung Galaxy Tab S7+ через USB и Windows MTP проверена текущая Release-сборка. Эти проверки проводились отдельно от 1 736 автотестов. Для окон WPF использован локальный проект `artifacts/solid-stage8-device/LiveExplorer.csproj` с настройками в памяти. На планшете создавались отдельные временные каталоги. После проверок все они удалены.

| Проверка | Результат | Локальный журнал в `artifacts/` |
|---|---|---|
| [WpdIntegrationSmoke](tools/WpdIntegrationSmoke/README.md) | Прошли передача в обоих направлениях, операции с папками, переименование, проверка SHA-256, вложенные архивы, шифрование и расшифровка TXT и PNG. При обнаружении повреждённой копии исходный файл сохранился | `solid-stage8-device-wpd.log` |
| Замена и отмена | Исходные данные сохранились при отмене после загрузки и после двух переименований. Перемещение с заменой прошло в обоих направлениях и на самом планшете | `solid-stage8-device-replacement.log` |
| Команды проводника WPF | При закрытии окна прогресса дерево и список уже отражали копирование и перемещение. Обновление, переименование и удаление во вложенной папке прошли. Независимое чтение через WPD подтвердило содержимое файла и последующее удаление тестового каталога | `solid-stage8-device-explorer.log` |
| Встроенный плеер | Открылись два JPEG и два беззвучных MP4 с кириллическими именами. Проверены переключение файлов и перемотка видео | `solid-stage8-device-media.log` |
| Два окна одной папки | Через интерфейс Windows заданы разные фильтры и выбраны разные файлы. Переходы, режим «Все файлы» и сворачивание дерева в первом окне сохранили адрес, дерево, фильтр, выделение и предпросмотр второго. После закрытия второго окна первое продолжило работать | `solid-stage8-device-ui.log` |
| Повторное открытие | Новое окно без заданного начального пути восстановило вложенную папку на планшете. Фильтр, выделение и история переходов сбросились. Переход на уровень вверх сработал | `solid-stage8-device-ui.log` |

Действия в двух окнах выполнены через элементы интерфейса Windows, включая щелчки по дереву, двойной щелчок по строке списка, кнопки навигации и закрытие окон с клавиатуры. Проверки передачи, замены, команд файловых операций и плеера выполнялись программно. Контрольное чтение с планшета подтвердило отсутствие каталогов четырёх тестовых серий (`artifacts/solid-stage8-device-audit.log`). Для физического подключения использовался MTP. ADB в этот прогон не входил.

#### Отключение USB и исправления

При имитации потери доступа к подключённому планшету оба окна очистили списки и заблокировали создание папок. Затем при физическом отключении кабеля в 16:36:43 устройство исчезло из списка дисков и оба окна сами перешли на `C:\`. После подключения в 16:37:12 кнопка «Назад» вернула в каждом окне 35 элементов хранилища. Оба события записаны в `artifacts/solid-stage8-device-simulated.log`. Исчезновение устройства из списка не имитировалось.

- Новый тест `TwoExplorers_RemovingCurrentDriveKeepsAddressUntilRetry` в [FileExplorerOpenWithWindowTests](CryptoBook.Tests/FileExplorerOpenWithWindowTests.cs) воспроизвёл переход на `C:\` в окнах WPF с подменой транспорта без предварительного изменения прав. До исправления тест падал (`artifacts/solid-stage8-usb-before.log`). При удалении ветви WPF выбирал первый доступный диск. [FileExplorerTreeInteractionBehavior](CryptoBook/Behaviors/FileExplorerTreeInteractionBehavior.cs) теперь снимает это автоматическое выделение и останавливает событие до команды навигации. Тест проверяет сохранение адреса, блокировку создания папок, пустой список, независимое восстановление обоих окон через «Повторить» и отсутствие лишнего перехода в истории.
- На корне устройства проводник показывал «0 B ГБ из 0 B ГБ». [FileExplorer.xaml](CryptoBook/Views/FileExplorer.xaml) и [TreeViewStyles.xaml](CryptoBook/Styles/TreeViewStyles.xaml) теперь используют общий шаблон. При неизвестной ёмкости он показывает только тип подключения и статус. Для локальных дисков единицы уже возвращает конвертер. Тест `DriveSummary_ShowsStatusOrCapacityWithOneUnitPerSize` проверяет оба варианта при смене данных строки.

**Повторная проверка физического отключения с исправленным обработчиком** прошла без имитации. При отключении USB в 16:47:09 оба окна сохранили адрес `/Внутреннее хранилище`, очистили списки, заблокировали создание папки и показали «Диск не готов» с кнопкой «Повторить». В 16:47:25 планшет снова появился в дереве. После нажатия «Повторить» в окне B восстановились все 35 элементов и выделение папки в дереве. Окно A оставалось в состоянии ожидания до отдельного нажатия «Повторить», после которого в нём тоже восстановились 35 элементов и выделение папки. В обоих окнах команда «Назад» оставалась недоступной. Журнал — `artifacts/solid-stage8-device-usb-recheck.log`.

При отдельной загрузке словаря XAML промежуточный стиль обращался к конвертеру до создания окна. В итоговом варианте загрузка отложена до применения шаблона. Все три проверки шаблона, дерева и переподключения прошли (`artifacts/solid-stage8-usb-template.log`).

В двух заново открытых окнах с итоговым шаблоном проверены статус `MTP • online`, единицы объёма локальных дисков и выделение папки подключённого планшета. Повторное чтение с устройства подтвердило отсутствие тестовых каталогов. Журналы — `artifacts/solid-stage8-device-labels.log` и `artifacts/solid-stage8-device-audit-final.log`.

Итоговая проверка после исправлений выполнена из корня проекта.

```powershell
dotnet build CryptoBook/CryptoBook.sln -c Release --no-restore
./tools/Run-ReleaseTests.ps1 -ResultsDirectory artifacts/TestResults/solid-stage8-usb-full
git diff --check
```

Сборка прошла без ошибок и предупреждений, `git diff --check` прошёл. В 14 отчётах TRX прошли все 1 738 тестов без пропусков. Сравнение с `artifacts/TestResults/solid-stage8-full/` подтвердило сохранение 1 736 тестов и добавление двух проверок выше. Журналы — `artifacts/solid-stage8-usb-full-build.log` и `artifacts/solid-stage8-usb-full.log`.

**Следующий шаг** — план разделения ответственности завершён. Дальнейшие задачи и текущий этап описаны в [плане рефакторинга и оптимизации](solid2.md).
