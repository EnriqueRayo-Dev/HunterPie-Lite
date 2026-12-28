using HunterPie.Core.Address.Map;
using HunterPie.Core.Client.Configuration.Enums;
using HunterPie.Core.Client.Localization;
using HunterPie.Core.Domain;
using HunterPie.Core.Domain.Process.Entity;
using HunterPie.Core.Extensions;
using HunterPie.Core.Game.Data.Definitions;
using HunterPie.Core.Game.Data.Repository;
using HunterPie.Core.Game.Entity.Enemy;
using HunterPie.Core.Game.Enums;
using HunterPie.Core.Game.Events;
using HunterPie.Core.Game.Services.Monster;
using HunterPie.Core.Observability.Logging;
using HunterPie.Core.Scan.Service;
using HunterPie.Core.Utils;
using HunterPie.Integrations.Datasources.Common.Entity.Enemy;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Definitions.Crypto;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Definitions.Monster;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Crypto;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Enemy.Data;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Utils;
using System.Collections.Immutable;

namespace HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Enemy;

public sealed class MHWildsMonster : CommonMonster
{
    private int _targetKey;
    private bool _isDeadOrCaptured;
    private readonly MonsterDefinition _definition;
    private readonly MHWildsMonsterBasicData _basicData;
    private bool _isInitialized;
    private readonly ILogger _logger = LoggerFactory.Create();

    private readonly MonsterVariantNameService _nameService;
    private readonly MHWildsMonsterTargetKeyManager _targetKeyManager;
    private readonly MHWildsCryptoService _cryptoService;
    private readonly nint _address;
    private readonly MHWildsMonsterAilment _enrage = new(MonsterAilmentRepository.Enrage);

    private readonly List<MHWildsMonsterAilment> _ailments = new(64);
    private readonly Dictionary<int, MHWildsMonsterAilment> _ailmentsByRawId = new(64);
    private readonly HashSet<int> _unknownActiveProbeIds = new();
    private readonly Dictionary<int, (int active, float cur, float max)> _mechProbeLast = new();
    private readonly List<MHWildsMonsterPart> _parts = new();
    private readonly List<MHWildsPartHealth> _partHealthScratch = new(32);
    private readonly List<MHWildsPartBreak> _partBreakScratch = new(32);

    internal IReadOnlyList<MHWildsMonsterPart> PartsList => _parts;
    internal IReadOnlyList<MHWildsMonsterAilment> AilmentsList => _ailments;
    internal int TargetKey => _targetKey;
    internal bool IsQuestTarget => _targetKeyManager.IsQuestTarget(_targetKey);
    internal bool IsDeadOrCaptured => _isDeadOrCaptured;

    public override string Name { get; }

    public override int Id { get; protected set; }

    private float _health = -1;
    public override float Health
    {
        get => _health;
        protected set
        {
            if (_health.Equals(value))
                return;

            _health = value;
            this.Dispatch(_onHealthChange);
        }
    }

    public override float MaxHealth { get; protected set; }

    private float _stamina;
    public override float Stamina
    {
        get => _stamina;
        protected set
        {
            if (_stamina.Equals(value))
                return;

            _stamina = value;
            this.Dispatch(_onStaminaChange);
        }
    }

    public override float MaxStamina { get; protected set; }

    private float _captureThreshold;
    public override float CaptureThreshold
    {
        get => _captureThreshold;
        protected set
        {
            if (_captureThreshold.Equals(value))
                return;

            _captureThreshold = value;
            this.Dispatch(_onCaptureThresholdChange, this);
        }
    }

    private bool _isEnrage;
    public override bool IsEnraged
    {
        get => _isEnrage;
        protected set
        {
            if (_isEnrage == value)
                return;

            _isEnrage = value;
            this.Dispatch(
                toDispatch: _onEnrageStateChange,
                data: EventArgs.Empty
            );
        }
    }

    private Target _target;
    public override Target Target
    {
        get => _target;
        protected set
        {
            if (_target == value)
                return;

            _target = value;
            this.Dispatch(_onTargetChange, new MonsterTargetEventArgs(this));
        }
    }

    private Target _manualTarget;
    public override Target ManualTarget
    {
        get => _manualTarget;
        protected set
        {
            if (_manualTarget == value)
                return;

            _manualTarget = value;
            this.Dispatch(_onTargetChange, new MonsterTargetEventArgs(this));
        }
    }

    public override VariantType Variant { get; protected set; }

    public override IReadOnlyCollection<IMonsterPart> Parts => _parts.ToImmutableArray();

    public override IReadOnlyCollection<IMonsterAilment> Ailments => _ailments.ToImmutableArray();

    public override IMonsterAilment Enrage => _enrage;

    private Crown _crown;
    public override Crown Crown
    {
        get => _crown;
        protected set
        {
            if (_crown == value)
                return;

            _crown = value;
            this.Dispatch(_onCrownChange);
        }
    }

    public override Element[] Weaknesses => _definition.Weaknesses;

    public override string[] Types => _definition.Types;

    public MHWildsMonster(
        IGameProcess process,
        IScanService scanService,
        nint address,
        MHWildsMonsterBasicData basicData,
        MHWildsCryptoService cryptoService,
        ILocalizationRepository localizationRepository,
        MHWildsMonsterTargetKeyManager targetKeyManager) : base(process, scanService)
    {
        _nameService = new MonsterVariantNameService(
            localizationRepository: localizationRepository,
            monsterNamesRepository: localizationRepository.WithScope("//Strings/Monsters/Wilds/Monster")
        );
        _targetKeyManager = targetKeyManager;
        _basicData = basicData;
        Variant = CalculateVariant();
        _address = address;
        Id = basicData.Id;

        Name = _nameService.GetName(
            id: Id,
            variant: Variant
        );

        _cryptoService = cryptoService;
        _definition = MonsterRepository.FindBy(
            game: GameType.Wilds,
            id: Id
        ) ?? MonsterRepository.UnknownDefinition;
    }

    [ScannableMethod]
    internal async Task GetTargetKey()
    {
        _targetKey = (int)await Memory.ReadPtrAsync(
            address: _address,
            offsets: AddressMap.GetOffsets("Monster::TargetKey")
        );

        if (_targetKey != 0 && !_isDeadOrCaptured)
            _targetKeyManager.AddMonster(_targetKey);
    }

    [ScannableMethod]
    internal async Task GetHealthAsync()
    {
        MHWildsMonsterHealth healthComponent = await Memory.DerefPtrAsync<MHWildsMonsterHealth>(
            address: _address,
            offsets: AddressMap.GetOffsets("Monster::Health")
        );
        MHWildsEncryptedFloat encryptedHealth = await Memory.ReadAsync<MHWildsEncryptedFloat>(
            address: healthComponent.HealthPointer
        );
        MHWildsEncryptedFloat encryptedMaxHealth = await Memory.ReadAsync<MHWildsEncryptedFloat>(
            address: healthComponent.MaxHealthPointer
        );

        MaxHealth = await _cryptoService.DecryptFloatAsync(encryptedMaxHealth);
        Health = await _cryptoService.DecryptFloatAsync(encryptedHealth);
    }

    [ScannableMethod]
    internal async Task GetStaminaAsync()
    {
        MHWildsAilment ailment = await Memory.DerefPtrAsync<MHWildsAilment>(
            address: _address,
            offsets: AddressMap.GetOffsets("Monster::Stamina")
        );


        if (ailment.IsActive == 1)
        {
            MaxStamina = ailment.Timer.Max;
            Stamina = MaxStamina - ailment.Timer.Current;
        }
        else
        {
            MHWildsBuildUp stamina = await ailment.BuildUpPointer.Deref(Memory);

            MaxStamina = stamina.Max;
            Stamina = stamina.Current;
        }
    }

    [ScannableMethod]
    internal async Task GetThresholdsAsync()
    {
        if (_definition is { IsNotCapturable: true })
        {
            CaptureThreshold = 0.0f;
            return;
        }

        MHWildsMonsterThresholds thresholds = await Memory.DerefPtrAsync<MHWildsMonsterThresholds>(
            address: _address,
            offsets: AddressMap.GetOffsets("Monster::Thresholds")
        );

        CaptureThreshold = thresholds.Capture;
    }

    [ScannableMethod]
    internal async Task GetAIAsync()
    {
        if (_isDeadOrCaptured)
            return;

        MHWildsMonsterAI ai = await Memory.DerefPtrAsync<MHWildsMonsterAI>(
            address: _address,
            offsets: AddressMap.GetOffsets("Monster::AI")
        );

        switch (ai.CurrentActionId)
        {
            case 0:
                _logger.Debug($"Killed monster {Name} [{_address:X08}]");
                _isDeadOrCaptured = true;
                this.Dispatch(_onDeath);
                break;

            case 10:
                _logger.Debug($"Captured monster {Name} [{_address:X08}]");
                _isDeadOrCaptured = true;
                this.Dispatch(_onCapture);
                break;
        }
    }

    [ScannableMethod]
    internal async Task GetCrownAsync()
    {
        if (_isDeadOrCaptured)
            return;

        MHWildsMonsterContext context = await Memory.DerefPtrAsync<MHWildsMonsterContext>(
            address: _address,
            offsets: AddressMap.GetOffsets("Monster::ContextData")
        );

        Position = context.Position.ToVector3();

        short size;
        // to handle Alpha Doshaguma
        // cmp dword ptr [rdx+48],10
        // jne MonsterHunterWilds.exe+79C635F
        // mov ax,0082
        if (Id == 0x10 && _basicData.RoleId == 1)
            size = 130;
        else
        {
            size = context switch
            {
                { HasFixedSize: true } => context.FixedSize,
                _ => context.Size
            };
        }

        Crown = size >= _definition.Size.Gold
            ? Crown.Gold
            : size >= _definition.Size.Silver
                ? Crown.Silver
                : size <= _definition.Size.Mini
                    ? Crown.Mini
                    : Crown.None;
    }

    [ScannableMethod]
    internal async Task GetEnrageAsync()
    {
        MHWildsAilment ailment = await Memory.DerefPtrAsync<MHWildsAilment>(
            address: _address,
            offsets: AddressMap.GetOffsets("Monster::Enrage")
        );

        MHWildsBuildUp buildUp = await ailment.BuildUpPointer.Deref(Memory);

        _enrage.Update(ailment);
        _enrage.Update(buildUp);
        IsEnraged = ailment.Timer.Current > 0;
    }

    [ScannableMethod]
    internal async Task GetTargetAsync()
    {
        nint monsterContextAddress = await Memory.ReadPtrAsync(
            address: _address,
            offsets: AddressMap.GetOffsets("Monster::Context")
        );
        nint targetAddress = await Memory.DerefAsync<nint>(
            address: AddressMap.GetAbsolute("Game::CameraManager"),
            offsets: AddressMap.GetOffsets("Camera::Monster::Target")
        );

        bool isTarget = monsterContextAddress == targetAddress;

        Target = (isTarget, targetAddress) switch
        {
            (true, _) => Target.Self,
            (false, 0) => Target.None,
            (false, _) => Target.Another
        };
    }

    [ScannableMethod]
    internal async Task GetAilmentsAsync()
    {
        nint ailmentsArray = await Memory.ReadPtrAsync(
            address: _address,
            offsets: AddressMap.GetOffsets("Monster::Ailments")
        );

        nint[] pointers = await Memory.ReadArraySafeAsync<nint>(ailmentsArray, 64);

        for (int i = 0; i < pointers.Length; i++)
        {
            nint ptr = pointers[i];
            if (ptr.IsNullPointer())
                continue;

            MHWildsAilment ailment = await Memory.ReadAsync<MHWildsAilment>(ptr);
            bool isNewAilment = !_ailmentsByRawId.TryGetValue(ailment.Id, out MHWildsMonsterAilment? ailmentEntity);

            if (isNewAilment)
            {
                AilmentDefinition? definition = MonsterAilmentRepository.FindBy(GameType.Wilds, ailment.Id);

                if (definition is null)
                {
                    // Lightweight read-only probe for unmapped IDs (e.g., Traps > ID 45) when they become active or build up
                    MHWildsBuildUp rawBu = await ailment.BuildUpPointer.Deref(Memory);
                    bool rawTriggered = ailment.IsActive == 1
                        || ailment.Timer.Current > 0.05f
                        || rawBu.Current > 0.5f;
                    if (rawTriggered && _unknownActiveProbeIds.Add(ailment.Id))
                    {
                        _logger.Info($"[AilmentProbe] Monster={Name} RawId={ailment.Id} (unlisted) Active={ailment.IsActive} Timer={ailment.Timer.Current:0.0}/{ailment.Timer.Max:0.0} BuildUp={rawBu.Current:0.0}/{rawBu.Max:0.0}");
                    }
                    else if (!rawTriggered)
                    {
                        _unknownActiveProbeIds.Remove(ailment.Id);
                    }
                    continue;
                }

                ailmentEntity = new MHWildsMonsterAilment(definition.Value);
                _ailmentsByRawId[ailment.Id] = ailmentEntity;
                _ailments.Add(ailmentEntity);
            }

            MHWildsBuildUp buildUp = await ailment.BuildUpPointer.Deref(Memory);

            ailmentEntity!.Update(ailment);
            ailmentEntity.Update(buildUp);

            // Lightweight read-only probe for unknown slots (e.g. Shock/Pitfall/Vine Traps) only on activation/buildup transitions
            if (ailmentEntity.Id.StartsWith("unk", StringComparison.OrdinalIgnoreCase))
            {
                bool unkTriggered = ailment.IsActive == 1
                    || ailment.Timer.Current > 0.05f
                    || buildUp.Current > 0.5f;
                if (unkTriggered && _unknownActiveProbeIds.Add(ailment.Id))
                {
                    _logger.Debug($"[AilmentProbe] Monster={Name} RawId={ailment.Id} Name={ailmentEntity.Id} Active={ailment.IsActive} Timer={ailment.Timer.Current:0.0}/{ailment.Timer.Max:0.0} BuildUp={buildUp.Current:0.0}/{buildUp.Max:0.0}");
                }
                else if (!unkTriggered)
                {
                    _unknownActiveProbeIds.Remove(ailment.Id);
                }
            }
            else if (ailment.Id is 13 or 25 or 27 or 28) // AILMENT_MOUNT (13), AILMENT_OFFSET (25) & AILMENT_POWERCLASH (27/28)
            {
                if (_mechProbeLast.TryGetValue(ailment.Id, out var prev))
                {
                    bool significantChange = prev.active != ailment.IsActive
                        || Math.Abs(buildUp.Max - prev.max) > 0.1f
                        || buildUp.Current > prev.cur + 0.25f
                        || (prev.cur >= 1f && buildUp.Current <= 0.1f);

                    if (significantChange)
                    {
                        _logger.Debug($"[MechProbe] Monster={Name} Id={ailmentEntity.Id}({ailment.Id}) Active={ailment.IsActive} Timer={ailment.Timer.Current:0.0}/{ailment.Timer.Max:0.0} BuildUp={buildUp.Current:0.0}/{buildUp.Max:0.0} Count={ailmentEntity.Counter} Delta={ailmentEntity.LastHitDelta:0.0}");
                        _mechProbeLast[ailment.Id] = (ailment.IsActive, buildUp.Current, buildUp.Max);
                    }
                    else if (buildUp.Current < prev.cur)
                    {
                        // Track slow decay silently without logging spam
                        _mechProbeLast[ailment.Id] = (ailment.IsActive, buildUp.Current, buildUp.Max);
                    }
                }
                else
                {
                    _mechProbeLast[ailment.Id] = (ailment.IsActive, buildUp.Current, buildUp.Max);
                }
            }

            if (isNewAilment)
                this.Dispatch(
                    toDispatch: _onNewAilmentFound,
                    data: ailmentEntity
                );
        }
    }

    [ScannableMethod]
    internal async Task GetPartsAsync()
    {
        MHWildsMonsterPartData partsData = await Memory.DerefPtrAsync<MHWildsMonsterPartData>(
            address: _address,
            offsets: AddressMap.GetOffsets("Monster::Parts")
        );

        _partHealthScratch.Clear();
        _partBreakScratch.Clear();

        nint[] partPointers = await Memory.ReadArraySafeAsync<nint>(partsData.PartsPointer, 64);
        for (int i = 0; i < partPointers.Length; i++)
            _partHealthScratch.Add(await Memory.ReadAsync<MHWildsPartHealth>(partPointers[i]));

        nint[] breakPointers = await Memory.ReadArraySafeAsync<nint>(
            address: partsData.BreakablePartsAssociationPointer,
            count: _partHealthScratch.Count
        );
        for (int i = 0; i < breakPointers.Length; i++)
            _partBreakScratch.Add(await Memory.ReadAsync<MHWildsPartBreak>(breakPointers[i]));

        if (!partsData.SeverablePartsPointer.IsNullPointer() && !partsData.SeverablePartsAssociationPointer.IsNullPointer())
        {
            nint[] removablePartPtrs = await Memory.ReadArraySafeAsync<nint>(partsData.SeverablePartsPointer, 32);
            for (int i = 0; i < removablePartPtrs.Length; i++)
                _partHealthScratch.Add(await Memory.ReadAsync<MHWildsPartHealth>(removablePartPtrs[i]));

            nint[] removableBreakPtrs = await Memory.ReadArraySafeAsync<nint>(
                address: partsData.SeverablePartsAssociationPointer,
                count: removablePartPtrs.Length
            );
            for (int i = 0; i < removableBreakPtrs.Length; i++)
                _partBreakScratch.Add(await Memory.ReadAsync<MHWildsPartBreak>(removableBreakPtrs[i]));
        }

        if (_partBreakScratch.Count != _partHealthScratch.Count)
            return;

        for (int index = 0; index < _partHealthScratch.Count; index++)
        {
            MHWildsPartHealth part = _partHealthScratch[index];
            MHWildsPartBreak partBreak = _partBreakScratch[index];

            MHWildsEncryptedFloat encryptedHealth = await Memory.ReadAsync<MHWildsEncryptedFloat>(part.HealthPointer);
            MHWildsEncryptedFloat encryptedMaxHealth = await Memory.ReadAsync<MHWildsEncryptedFloat>(part.MaxHealthPointer);

            var data = new UpdatePartData
            {
                IsBreakable = partBreak is { IsEnabled: true, IsSeverable: false },
                IsSeverable = partBreak is { IsEnabled: true, IsSeverable: true },
                BreakMultiplier = partBreak.HealthMultiplier,
                MaxBreaks = partBreak.MaxBreaks,
                Breaks = partBreak.Breaks,
                Health = await _cryptoService.DecryptFloatAsync(encryptedHealth),
                MaxHealth = await _cryptoService.DecryptFloatAsync(encryptedMaxHealth),
                HealthResetCount = part.Count
            };

            bool isNewPart = index >= _parts.Count;

            if (isNewPart)
            {
                MonsterPartDefinition definition = index < _definition.Parts.Length
                    ? _definition.Parts[index]
                    : new MonsterPartDefinition { String = $"unk (id: {index})" };

                _parts.Add(new MHWildsMonsterPart(definition));
            }

            MHWildsMonsterPart partEntity = _parts[index];

            partEntity.Update(data);

            if (isNewPart)
                this.Dispatch(
                    toDispatch: _onNewPartFound,
                    data: partEntity
                );
        }
    }

    [ScannableMethod]
    internal Task FinishInitialization()
    {
        if (_isInitialized)
            return Task.CompletedTask;

        _logger.Debug($"Initialized {Name} at address {_address:X} with id: {Id} and target key {_targetKey}");
        _isInitialized = true;

        this.Dispatch(
            toDispatch: _onWeaknessesChange,
            data: Weaknesses
        );

        if (!_isDeadOrCaptured)
            this.Dispatch(
                toDispatch: _onSpawn,
                data: EventArgs.Empty
            );

        return Task.CompletedTask;
    }

    private VariantType CalculateVariant()
    {
        VariantType variant = _basicData.LegendaryId switch
        {
            2 => VariantType.ArchTempered,
            1 => VariantType.Tempered,
            _ => VariantType.Normal
        };
        variant |= _basicData.RoleId switch
        {
            3 => VariantType.Frenzy,
            _ => VariantType.Normal
        };

        return variant;
    }
}