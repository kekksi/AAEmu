using System.Reflection;

using AAEmu.Commons.Utils;
using AAEmu.Game.Core.Managers;
using AAEmu.Game.Core.Network.Game;
using AAEmu.Game.Core.Packets;
using AAEmu.Game.Models.Game.DoodadObj;
using AAEmu.Game.Models.Game.Skills;
using AAEmu.Game.Models.Game.Skills.Effects;
using AAEmu.Game.Models.Game.Skills.Effects.Enums;
using AAEmu.Game.Models.Game.Skills.Plots;
using AAEmu.Game.Models.Game.Skills.Plots.Tree;
using AAEmu.Game.Models.Game.Skills.Plots.Type;
using AAEmu.Game.Models.Game.Skills.Static;
using AAEmu.Game.Models.Game.Skills.Templates;
using AAEmu.Game.Models.Game.Units;

namespace AAEmu.UnitTests.Game.Models.Game.Skills;

/// <summary>
/// Skills and buffs that are referenced by the game data but have no template must be skipped, not throw.
/// </summary>
[NotInParallel]
public class MissingSkillDataTests
{
    private const uint MissingSkillId = 999;
    private const uint MissingBuffEffectId = 1;
    private const uint ValidBuffEffectId = 2;
    private const uint RecordingEffectId = 3;
    private const uint ValidBuffId = 50;

    private static readonly FieldInfo s_singletonField = typeof(Singleton<SkillManager>)
        .GetField("s_instance", BindingFlags.Static | BindingFlags.NonPublic);

    private readonly RecordingEffect _recordingEffect = new();
    private object _previousSkillManager;

    [Before(Test)]
    public void Setup()
    {
        var skillManager = new SkillManager(Mock.Of<IAnimationManager>().Object, Mock.Of<IPlotManager>().Object);
        SetField(skillManager, "_skills", new Dictionary<uint, SkillTemplate>());
        SetField(skillManager, "_skillReagents", new Dictionary<uint, SkillReagent>());
        SetField(skillManager, "_skillProducts", new Dictionary<uint, SkillProduct>());
        SetField(skillManager, "_effects", new Dictionary<string, Dictionary<uint, EffectTemplate>>
        {
            ["BuffEffect"] = new()
            {
                [MissingBuffEffectId] = new BuffEffect { Chance = 100 },
                // A negative chance never applies the buff, only the channel tracking matters here
                [ValidBuffEffectId] = new BuffEffect { Chance = -1, Buff = new BuffTemplate { Id = ValidBuffId } }
            },
            ["RecordingEffect"] = new() { [RecordingEffectId] = _recordingEffect }
        });

        _previousSkillManager = s_singletonField.GetValue(null);
        s_singletonField.SetValue(null, skillManager);
    }

    [After(Test)]
    public void Teardown()
    {
        s_singletonField.SetValue(null, _previousSkillManager);
    }

    [Test]
    public async Task UseSkill_MissingTemplateOnUnit_ReturnsInvalidSkill()
    {
        var caster = new TestUnit { ObjId = 1 };

        var result = caster.UseSkill(MissingSkillId, new TestUnit { ObjId = 2 });

        await Assert.That(result).IsEqualTo(SkillResult.InvalidSkill);
    }

    [Test]
    public async Task UseSkill_MissingTemplateOnDoodad_ReturnsInvalidSkill()
    {
        var caster = new TestUnit { ObjId = 1 };

        var result = caster.UseSkill(MissingSkillId, new Doodad { ObjId = 3 });

        await Assert.That(result).IsEqualTo(SkillResult.InvalidSkill);
    }

    [Test]
    public async Task ApplyEffects_MissingBuff_StillAppliesOtherEffects()
    {
        var caster = new TestUnit { ObjId = 1 };
        var target = new TestUnit { ObjId = 2 };
        var template = new SkillTemplate { Id = 1, TargetType = SkillTargetType.AnyUnit, TargetSelection = SkillTargetSelection.Target };
        foreach (var effect in new EffectTemplate[] { new BuffEffect { Chance = 100 }, _recordingEffect })
        {
            template.Effects.Add(new SkillEffect
            {
                Template = effect,
                ApplicationMethod = SkillEffectApplicationMethod.Target,
                Chance = 100,
                EndLevel = byte.MaxValue
            });
        }

        new Skill(template).ApplyEffects(caster, new SkillCasterUnit(caster.ObjId), target, new SkillCastUnitTarget(target.ObjId), null);

        await Assert.That(_recordingEffect.Targets.Count).IsEqualTo(1);
        await Assert.That(_recordingEffect.Targets[0]).IsSameReferenceAs(target);
    }

    [Test]
    public async Task ApplyEffect_ChanneledMissingBuff_TracksOnlyValidBuffAndAppliesOtherEffects()
    {
        var caster = new TestUnit { ObjId = 1 };
        var target = new TestUnit { ObjId = 2 };
        var state = new PlotState(caster, new SkillCasterUnit(caster.ObjId), target, new SkillCastUnitTarget(target.ObjId),
            null, new Skill(new SkillTemplate { Id = 1 }));
        var targetInfo = new PlotTargetInfo(caster, target) { EffectedTargets = [target] };
        var plotEvent = new PlotEventTemplate { Id = 1, PlotId = 1 };
        byte flag = 0;

        CreatePlotEffect(MissingBuffEffectId, "BuffEffect").ApplyEffect(state, targetInfo, plotEvent, ref flag, true);
        CreatePlotEffect(ValidBuffEffectId, "BuffEffect").ApplyEffect(state, targetInfo, plotEvent, ref flag, true);
        CreatePlotEffect(RecordingEffectId, "RecordingEffect").ApplyEffect(state, targetInfo, plotEvent, ref flag, true);

        await Assert.That(state.ChanneledBuffs.Count).IsEqualTo(1);
        await Assert.That(state.ChanneledBuffs[0].buffId).IsEqualTo(ValidBuffId);
        await Assert.That(_recordingEffect.Targets.Count).IsEqualTo(1);
    }

    [Test]
    public async Task BuffEffect_MissingBuff_HasNoBuffIdAndNoActionTime()
    {
        var effect = new BuffEffect();

        await Assert.That(effect.BuffId).IsEqualTo(0u);
        await Assert.That(effect.OnActionTime).IsFalse();
    }

    private static PlotEventEffect CreatePlotEffect(uint id, string type)
    {
        return new PlotEventEffect
        {
            ActualId = id,
            ActualType = type,
            SourceId = PlotEffectSource.Source,
            TargetId = PlotEffectTarget.Target
        };
    }

    private static void SetField(SkillManager manager, string name, object value)
    {
        typeof(SkillManager).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(manager, value);
    }

    private sealed class RecordingEffect : EffectTemplate
    {
        public List<BaseUnit> Targets { get; } = [];

        public override bool OnActionTime => false;

        public override void Apply(BaseUnit caster, SkillCaster casterObj, BaseUnit target, SkillCastTarget targetObj,
            CastAction castObj, EffectSource source, SkillObject skillObject, DateTime time,
            CompressedGamePackets packetBuilder = null)
        {
            Targets.Add(target);
        }
    }

    private sealed class TestUnit : Unit
    {
        public override void BroadcastPacket(GamePacket packet, bool self)
        {
        }
    }
}
