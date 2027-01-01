using System.Collections.ObjectModel;
using System.ComponentModel;

namespace GoodbyeAhmet.Rooms
{
    /// <summary>One line of the member list on screen.</summary>
    public sealed class RoomMemberRow(string name, string address) : INotifyPropertyChanged
    {
        public string Name { get; } = name;
        public string Address { get; } = address;

        private string _latency = "";
        public string Latency
        {
            get => _latency;
            set
            {
                if (_latency == value) return;
                _latency = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Latency)));
            }
        }

        private bool? _direct;
        /// <summary>False while traffic to this member goes through the relay. Null for the user's own line.</summary>
        public bool? Direct
        {
            get => _direct;
            set
            {
                if (_direct == value) return;
                _direct = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDirect)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRelayed)));
            }
        }

        public bool IsDirect => _direct == true;
        public bool IsRelayed => _direct == false;

        public event PropertyChangedEventHandler? PropertyChanged;

        private bool IsSame(RoomMemberRow other) => Name == other.Name && Address == other.Address;

        /// <summary>Changes only what differs, so a row does not blink or lose focus every refresh.</summary>
        public static void Update(ObservableCollection<RoomMemberRow> rows, IReadOnlyList<RoomMemberRow> wanted)
        {
            foreach (var gone in rows.Where(row => !wanted.Any(row.IsSame)).ToList()) rows.Remove(gone);
            for (var i = 0; i < wanted.Count; i++)
            {
                var row = rows.FirstOrDefault(wanted[i].IsSame);
                if (row == null) rows.Insert(i, row = wanted[i]);
                else if (rows.IndexOf(row) != i) rows.Move(rows.IndexOf(row), i);
                row.Latency = wanted[i].Latency;
                row.Direct = wanted[i].Direct;
            }
            while (rows.Count > wanted.Count) rows.RemoveAt(rows.Count - 1);
        }
    }
}
