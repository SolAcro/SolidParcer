using SolidParcer.Models;
using System.Collections.Generic;

namespace SolidParcer.Interfaces
{
    public interface IDataProcessingService
    {
        void AssignGender(List<ParticipantRecord> records);
        void CalculatePlaces(List<ParticipantRecord> records);
        List<ParticipantRecord> RemoveDuplicates(List<ParticipantRecord> records);

        /// <summary>
        /// Возвращает копии записей с пересчитанными местами 1…N по времени
        /// внутри переданной подвыборки. Исходный список не изменяется.
        /// Нужен, чтобы в файлах «По полу» и «По категориям» места шли с 1.
        /// </summary>
        List<ParticipantRecord> RecalculatePlaces(List<ParticipantRecord> records);
    }
}