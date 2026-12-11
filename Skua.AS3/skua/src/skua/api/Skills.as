package skua.api {

import skua.Main;

public class Skills {

    public function Skills() {
        super();
    }

    private static function isGenuineAutoAttack(skill:*):Boolean {
        return skill != null && (skill.auto == true || (skill.typ != null && String(skill.typ).toLowerCase() == "aa"));
    }

    /**
     * Milliseconds until the game's own time check (World.actionTimeCheck) lets the skill through: the global
     * cooldown and the skill's own cooldown with haste, whichever ends later. Genuine auto-attacks skip GCD.
     */
    private static function timeLeft(skill:*):Number {
        var world:* = Main.instance.game.world;
        var currentTime:Number = new Date().getTime();
        var leaf:* = world.myAvatar != null ? world.myAvatar.dataLeaf : null;
        var haste:Number = leaf != null && leaf.sta != null ? Number(leaf.sta.$tha) : 0;
        var hasteMultiplier:Number = 1 - Math.min(Math.max(isNaN(haste) ? 0 : haste, -1), 0.5);
        var cooldown:Number = skill.OldCD != null ? skill.OldCD : skill.cd;
        var own:Number = Math.round(cooldown * hasteMultiplier) - (currentTime - skill.ts);
        var global:Number = isGenuineAutoAttack(skill) ? 0 : (world.GCD - (currentTime - world.GCDTS));
        var left:Number = Math.max(0, own, global);
        return isNaN(left) ? 0 : left;
    }

    private static function actionTimeCheck(skill:*):Boolean {
        if (timeLeft(skill) > 0) {
            return false;
        }
        delete skill.OldCD;
        return true;
    }

    /**
     * What else World.testAction refuses before it uses a skill: the target, mana, the potion slot and stuns. With
     * ignoreTarget the target is not checked (the game picks one in range itself).
     */
    private static function canAct(world:*, skill:*, ignoreTarget:Boolean):Boolean {
        var leaf:* = world.myAvatar != null ? world.myAvatar.dataLeaf : null;
        if (leaf == null || leaf.sta == null) {
            return false;
        }
        // Self ("s") and friendly ("f") skills need no enemy target.
        if (!ignoreTarget && skill.tgt != "s" && skill.tgt != "f") {
            var target:* = world.myAvatar.target;
            if (target == null || target.dataLeaf == null || target.dataLeaf.intHP <= 0) {
                return false;
            }
        }
        if (skill.sp != null && Number(skill.sp) > 0 && world.checkSP != null && !world.checkSP(skill)) {
            return false;
        }
        if (skill.mp != null && Math.round(skill.mp * leaf.sta["$cmc"]) > leaf.intMP) {
            return false;
        }
        if (skill.ref == "i1" && (skill.sArg1 == "" || (world.lockdownPots && new Date().getTime() - world.lockdownPotsTS <= 5000))) {
            return false;
        }
        if (leaf.auras != null) {
            for each (var aura:* in leaf.auras) {
                var category:String = aura != null && aura.cat != null ? String(aura.cat).replace(/\s+/g, "").toLowerCase() : "";
                if (category == "stun" || category == "stone" || category == "paralyze" || category == "disable" || category == "disabled") {
                    return false;
                }
            }
        }
        return true;
    }

    public static function canUseSkill(index:int, ignoreTarget:Boolean = false):String {
        var world:* = Main.instance.game.world;
        var skill:* = world.actions != null && world.actions.active != null ? world.actions.active[index] : null;
        return (skill != null && skill.isOK && !skill.skillLock && !skill.lock && timeLeft(skill) == 0 && canAct(world, skill, ignoreTarget)).toString();
    }

    /** Milliseconds until the skill's cooldown (its own or the global one) has ended; 0 when it has. */
    public static function skillCooldownRemaining(index:int):String {
        var world:* = Main.instance.game.world;
        var skill:* = world.actions != null && world.actions.active != null ? world.actions.active[index] : null;
        return (skill != null ? timeLeft(skill) : 0).toString();
    }

    /** Milliseconds until the global cooldown that follows every skill used has ended; 0 when it has. */
    public static function globalCooldownRemaining():String {
        var world:* = Main.instance.game.world;
        var left:Number = Math.max(0, world.GCD - (new Date().getTime() - world.GCDTS));
        return (isNaN(left) ? 0 : left).toString();
    }

    private static function clearActorSpFXQueue(mc:*):void {
        if (mc == null) {
            return;
        }
        if (mc.clearSpFXQueue != null) {
            mc.clearSpFXQueue();
        }
        if (mc.spFX != null) {
            mc.spFX.strl = "";
        }
    }

    public static function clearSelfSpFXQueue():void {
        var world:* = Main.instance != null && Main.instance.game != null ? Main.instance.game.world : null;
        if (world != null && world.myAvatar != null) {
            clearActorSpFXQueue(world.myAvatar.pMC);
        }
    }

    public static function clearSpFXQueueForTag(cInf:String):void {
        if (cInf == null || cInf == "") {
            return;
        }
        var world:* = Main.instance != null && Main.instance.game != null ? Main.instance.game.world : null;
        if (world == null) {
            return;
        }
        if (cInf.indexOf("p:") == 0) {
            var uid:String = cInf.substr(2);
            var avt:* = (world.avatars != null) ? (world.avatars[uid] != null ? world.avatars[uid] : world.avatars[int(uid)]) : null;
            if (avt != null) {
                clearActorSpFXQueue(avt.pMC);
            }
        } else if (cInf.indexOf("m:") == 0) {
            var monId:String = cInf.substr(2);
            var mon:* = null;
            if ("getMonster" in world && world.getMonster is Function) {
                mon = world.getMonster(int(monId));
            }
            if (mon == null && world.monsters != null) {
                mon = world.monsters[int(monId)] != null ? world.monsters[int(monId)] : world.monsters[monId];
            }
            if (mon != null) {
                clearActorSpFXQueue(mon.pMC);
            }
        }
    }

    public static function useSkill(index:int):String {
        var world:* = Main.instance.game.world;
        var skill:* = world.actions.active[index];
        if (skill != null && actionTimeCheck(skill)) {
            clearSelfSpFXQueue();
            world.testAction(skill);
            return true.toString();
        }

        return false.toString();
    }
}
}
