package skua.module {
import flash.events.Event;
import flash.utils.getTimer;

import skua.Main;

public class Modules {
    private static var _modules:* = {};

    public static function getModule(name:String):Module {
        return _modules[name];
    }

    public static function registerModule(m:Module):void {
        _modules[m.name] = m;
    }

    public static function enable(name:String):void {
        var module:Module = getModule(name);
        if (module != null) {
            var toggle:Boolean = !module.enabled;
            module.enabled = true;
            if (toggle) {
                module.onToggle(Main.instance.getGame());
            }
        }
    }

    public static function disable(name:String):void {
        var module:Module = getModule(name);
        if (module != null) {
            var toggle:Boolean = module.enabled;
            module.enabled = false;
            if (toggle) {
                module.onToggle(Main.instance.getGame());
            }
        }
    }

    private static const FRAME_UPDATE_INTERVAL:int = 100;
    private static var _lastFrameUpdate:int = 0;

    public static function handleFrame(e:Event):void {
        var now:int = getTimer();
        if (now - _lastFrameUpdate < FRAME_UPDATE_INTERVAL) {
            return;
        }
        _lastFrameUpdate = now;

        var game:* = Main.instance.getGame();
        if (game == null) {
            return;
        }

        clearSuppressedSpFXQueues(game, false);

        for (var name:String in _modules) {
            var module:Module = _modules[name];
            if (module.enabled) {
                try {
                    module.onFrame(game);
                } catch (err:Error) {
                }
            }
        }
    }

    public static function init():void {
        registerModule(new QuestRequirementWiki());
        registerModule(new QuestItemRates());
        registerModule(new HidePlayers());
        registerModule(new DisableCollisions());
        registerModule(new DisableFX());
        registerModule(new StreamerMode());
        registerModule(new DamageNumbers());
        registerModule(new NativeFramesEnhancer());
    }

    public static function clearAllSpFXQueues():void {
        try {
            clearSuppressedSpFXQueues(Main.instance.getGame(), true);
        } catch (err:Error) {
        }
    }

    private static function clearSuppressedSpFXQueues(game:*, force:Boolean):void {
        try {
            if (game == null || game.world == null || game.world.avatars == null) {
                return;
            }
            var prefs:* = game.litePreference != null ? game.litePreference.data : null;
            var disSelf:Boolean = prefs != null && Boolean(prefs.bDisSelfMAnim);
            var disSkill:Boolean = prefs != null && Boolean(prefs.bDisSkillAnim);
            var animSelf:Boolean = prefs != null && prefs.dOptions != null && Boolean(prefs.dOptions["animSelf"]);
            var noShowAnims:Boolean = !Boolean(game.world.showAnimations);
            var crowdOn:Boolean = Boolean(game.crowdOn);

            if (!force && !disSelf && !disSkill && !noShowAnims && !crowdOn) {
                return;
            }

            var avatars:* = game.world.avatars;
            for (var id:* in avatars) {
                var avt:* = avatars[id];
                if (avt == null || avt.pMC == null) {
                    continue;
                }
                var isSelf:Boolean = Boolean(avt.isMyAvatar);
                var hiddenOther:Boolean = !isSelf && avt.pMC.mcChar != null && !avt.pMC.mcChar.visible;
                var shouldClear:Boolean = force || noShowAnims || hiddenOther
                    || (isSelf ? (disSelf || (disSkill && !animSelf)) : (disSkill || crowdOn));
                if (!shouldClear) {
                    continue;
                }
                if (avt.pMC.clearSpFXQueue != null) {
                    avt.pMC.clearSpFXQueue();
                }
                if (avt.pMC.spFX != null) {
                    avt.pMC.spFX.strl = "";
                }
            }
        } catch (err:Error) {
        }
    }
}
}
