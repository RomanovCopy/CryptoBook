using CryptoBook.DTO;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CryptoBook.Interfaces
{
    public interface IFileClipboardService:IService
    {
        // Поместить в буфер пути для копирования
        void SetCopy(IEnumerable<string> sourcePaths);

        // Поместить в буфер пути для перемещения (вырезать)
        void SetMove(IEnumerable<string> sourcePaths);

        // Верхнеуровневые объекты уже проверены и сгруппированы по ключам провайдера.
        void SetOperationItems(IReadOnlyList<ISystemItem> items, ClipboardOperationKind operation);

        // Вернуть текущие данные буфера
        ClipboardData GetData();

        // Очистить буфер явно (например, после успешного Cut+Paste)
        void Clear();

        // Завершение вставки не должно очищать более новый буфер другого окна.
        void ClearIfCurrent(ClipboardData source);

    }
}
