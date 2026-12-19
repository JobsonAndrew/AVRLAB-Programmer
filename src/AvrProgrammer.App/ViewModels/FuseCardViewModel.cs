using System.Collections.ObjectModel;
using System.ComponentModel;
using AvrProgrammer.Core.Models;

namespace AvrProgrammer.App.ViewModels;

public sealed class FuseBitViewModel : ObservableObject
{
    private readonly FuseCardViewModel _card;

    public FuseBitViewModel(FuseCardViewModel card, FuseBitProfile profile)
    {
        _card = card;
        Profile = profile;
    }

    public FuseBitProfile Profile { get; }
    public int Bit => Profile.Bit;
    public string Name => Profile.Name;
    public string Description => Profile.Description;
    public bool IsReserved => Profile.IsReserved;
    public bool CanToggle => !Profile.IsReserved;

    /// <summary>Для fuse-битов «включено» означает «запрограммирован», то есть 0.</summary>
    public bool IsProgrammed
    {
        get => !Profile.IsReserved && FuseByteProfile.IsProgrammed(_card.TargetValue, Profile.Bit);
        set
        {
            if (Profile.IsReserved || IsProgrammed == value)
                return;

            _card.ToggleBit(Profile.Bit, value);
            NotifyStateChanged();
        }
    }

    public string RawValueText =>
        Profile.IsReserved ? "—" : FuseByteProfile.IsProgrammed(_card.TargetValue, Profile.Bit) ? "0" : "1";

    public string StateText => Profile.IsReserved
        ? "зарезервирован"
        : IsProgrammed ? "запрограммирован (0)" : "не запрограммирован (1)";

    public void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(IsProgrammed));
        OnPropertyChanged(nameof(RawValueText));
        OnPropertyChanged(nameof(StateText));
    }
}

/// <summary>Карточка одного fuse- или lock-байта с hex-полем, битами и текущим значением из МК.</summary>
public sealed class FuseCardViewModel : ObservableObject, IDisposable
{
    private readonly ProgrammerState _state;
    private bool _syncing;
    private string _targetText;
    private byte _targetValue;
    private bool _hasError;
    private string _errorText = string.Empty;

    public FuseCardViewModel(ProgrammerState state, FuseByteProfile profile)
    {
        _state = state;
        Profile = profile;
        Bits = new ObservableCollection<FuseBitViewModel>(
            profile.DisplayBits.Select(bit => new FuseBitViewModel(this, bit)));

        var raw = state.GetFuseTargetHex(profile.Key);
        if (HexInput.TryParseByteLoose(raw, out var parsed))
        {
            _targetValue = parsed;
            _targetText = HexInput.ToHex(parsed);
        }
        else
        {
            _targetValue = profile.DefaultValue;
            _targetText = string.IsNullOrWhiteSpace(raw) ? HexInput.ToHex(profile.DefaultValue) : raw;
            _hasError = true;
            _errorText = "Некорректное значение.";
        }

        _state.SetFuseInputValid(profile.Key, !_hasError);
        _state.PropertyChanged += StateOnPropertyChanged;
    }

    public FuseByteProfile Profile { get; }
    public ObservableCollection<FuseBitViewModel> Bits { get; }

    public string Key => Profile.Key;
    public string KeyBadge => Profile.Key.ToUpperInvariant();
    public string Title => Profile.Title;
    public string Description => Profile.Description;
    public bool IsLock => Profile is LockProfile;
    public string ReadHex => _state.GetFuseReadHex(Key);
    public string DefaultHex => HexInput.ToHex(Profile.DefaultValue);

    public bool IsDefaultValue => _targetValue == Profile.DefaultValue;

    public byte TargetValue => _targetValue;

    public string TargetHex
    {
        get => _targetText;
        set
        {
            var newText = value ?? string.Empty;
            if (_targetText == newText)
                return;

            _targetText = newText;
            OnPropertyChanged();

            if (HexInput.TryParseByteExact(newText, out var parsed))
            {
                SetError(false, string.Empty);
                _state.SetFuseInputValid(Key, true);
                if (parsed != _targetValue)
                {
                    _targetValue = parsed;
                    RaiseTargetChanged();
                    PushState();
                }
            }
            else
            {
                SetError(true, "Введите ровно две hex-цифры, например 0x62.");
                _state.SetFuseInputValid(Key, false);
            }
        }
    }

    public bool HasError
    {
        get => _hasError;
        private set => SetProperty(ref _hasError, value);
    }

    public string ErrorText
    {
        get => _errorText;
        private set => SetProperty(ref _errorText, value);
    }

    // --------------------------------------------------------------- lock-режим

    public LockProtectionLevel LockLevel =>
        Profile is LockProfile lockProfile ? lockProfile.GetLevel(_targetValue) : LockProtectionLevel.Unlocked;

    public string LockStateText =>
        Profile is LockProfile lockProfile ? lockProfile.DescribeState(_targetValue) : string.Empty;

    // ------------------------------------------------------------------ операции

    internal void ToggleBit(int bit, bool programmed)
    {
        var next = FuseByteProfile.SetProgrammed(_targetValue, bit, programmed);
        if (next == _targetValue)
            return;

        _targetValue = next;
        _targetText = HexInput.ToHex(next);
        SetError(false, string.Empty);
        RaiseTargetChanged();
        PushState();
    }

    private void PushState()
    {
        _syncing = true;
        try
        {
            _state.SetFuseTargetValue(Key, _targetValue);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RaiseTargetChanged()
    {
        OnPropertyChanged(nameof(TargetHex));
        OnPropertyChanged(nameof(TargetValue));
        OnPropertyChanged(nameof(IsDefaultValue));
        OnPropertyChanged(nameof(LockLevel));
        OnPropertyChanged(nameof(LockStateText));
        foreach (var bit in Bits)
            bit.NotifyStateChanged();
    }

    private void SetError(bool hasError, string message)
    {
        HasError = hasError;
        ErrorText = message;
    }

    private void SyncTargetFromState()
    {
        var raw = _state.GetFuseTargetHex(Key);
        if (HexInput.TryParseByteLoose(raw, out var value))
        {
            if (_targetValue == value && _targetText == HexInput.ToHex(value) && !HasError)
                return;

            _targetValue = value;
            _targetText = HexInput.ToHex(value);
            SetError(false, string.Empty);
            _state.SetFuseInputValid(Key, true);
            RaiseTargetChanged();
        }
        else
        {
            _state.SetFuseInputValid(Key, false);
            if (_targetText != raw)
            {
                _targetText = raw;
                OnPropertyChanged(nameof(TargetHex));
                SetError(true, "Введите ровно две hex-цифры, например 0x62.");
            }
        }
    }

    private void StateOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == TargetPropertyName(Key))
        {
            if (!_syncing)
                SyncTargetFromState();
        }
        else if (e.PropertyName == ReadPropertyName(Key))
        {
            OnPropertyChanged(nameof(ReadHex));
        }
        else if (e.PropertyName == nameof(ProgrammerState.LockTargetHex) && IsLock)
        {
            if (!_syncing)
                SyncTargetFromState();
        }
    }

    public void Dispose() => _state.PropertyChanged -= StateOnPropertyChanged;

    public static string TargetPropertyName(string key) => key.ToLowerInvariant() switch
    {
        AvrMemory.Low => nameof(ProgrammerState.LowTargetHex),
        AvrMemory.High => nameof(ProgrammerState.HighTargetHex),
        AvrMemory.Extended => nameof(ProgrammerState.ExtTargetHex),
        AvrMemory.Lock => nameof(ProgrammerState.LockTargetHex),
        _ => string.Empty
    };

    public static string ReadPropertyName(string key) => key.ToLowerInvariant() switch
    {
        AvrMemory.Low => nameof(ProgrammerState.LowReadHex),
        AvrMemory.High => nameof(ProgrammerState.HighReadHex),
        AvrMemory.Extended => nameof(ProgrammerState.ExtReadHex),
        AvrMemory.Lock => nameof(ProgrammerState.LockReadHex),
        _ => string.Empty
    };
}
