package skua.module {
import flash.display.DisplayObjectContainer;
import flash.display.Stage;
import flash.events.Event;
import flash.text.TextField;
import flash.text.TextFormat;
import skua.Main;

/**
 * Uses AQW's native privacy settings, hides other players, and anonymizes the
 * player's displayed name while streamer mode is active.
 */
public class StreamerMode extends Module {
    private static var _instance:StreamerMode = null;
    private static var _customName:String = "";
    private static var _customGuild:String = "";
    private static var _hookedStage:Stage = null;
    private static var _enabledHidePlayersForStreamer:Boolean = false;
    private static var _modifiedTextFields:Array = [];
    private static var _savedLitePrefs:Object = null;

    private static const OVERLAY_TI:String = "_skuaStreamerTi";
    private static const OVERLAY_TG:String = "_skuaStreamerTg";
    private static const OVERLAY_NAME:String = "_skuaStreamerName";
    private static const OVERLAY_AREA:String = "_skuaStreamerArea";

    public function StreamerMode() {
        super("StreamerMode");
        _instance = this;
        try {
            if (Main.instance != null && Main.instance.external != null) {
                Main.instance.external.addCallback("setStreamerMode", setStreamerMode);
                Main.instance.external.addCallback("setStreamerCustomName", setCustomName);
                Main.instance.external.addCallback("setStreamerCustomGuild", setCustomGuild);
            }
        } catch (err:Error) {}
    }

    private static function parseBool(v:*):Boolean {
        return (v === true || v === 1 || String(v).toLowerCase() == "true");
    }

    public static function setStreamerMode(enable:*):void {
        var next:Boolean = parseBool(enable);
        if (_instance == null) return;
        var changed:Boolean = (_instance.enabled != next);
        _instance.enabled = next;
        if (changed) {
            _instance.onToggle(Main.instance != null ? Main.instance.getGame() : null);
        } else if (next) {
            _instance.applyStreamer(Main.instance != null ? Main.instance.getGame() : null);
        }
    }

    public static function setCustomName(name:*):void {
        _customName = (name != null) ? String(name).replace(/^\s+|\s+$/g, "") : "";
        if (_instance != null && _instance.enabled) {
            _instance.applyStreamer(Main.instance != null ? Main.instance.getGame() : null);
        }
    }

    public static function setCustomGuild(guild:*):void {
        _customGuild = (guild != null) ? String(guild).replace(/^\s+|\s+$/g, "") : "";
        if (_instance != null && _instance.enabled) {
            _instance.applyStreamer(Main.instance != null ? Main.instance.getGame() : null);
        }
    }

    private static function getClassDisplayName(avt:*):String {
        if (avt != null && avt.objData != null && avt.objData.strClassName != null) {
            var cls:String = String(avt.objData.strClassName);
            if (cls.length > 0 && cls != "null") {
                return cls;
            }
        }
        return "Adventurer";
    }

    private static function isPlayerTarget(avt:*, target:*):Boolean {
        if (target == null) return false;
        if (target == avt) return true;
        return (target.pMC != null && target.objData != null && target.objData.strClassName != null);
    }

    override public function onToggle(game:*):void {
        if (!game || !game.world) return;
        if (enabled) {
            ensureStageHook(game);
            enableHidePlayersModule();
            applyLitePreferenceOverrides(game);
            applyStreamer(game);
        } else {
            disableHidePlayersModule();
            restoreLitePreferences(game);
            restoreVisuals(game);
        }
    }

    override public function onFrame(game:*):void {
        if (!enabled) return;
        ensureStageHook(game);
        enableHidePlayersModule();
        applyLitePreferenceOverrides(game);
        applyStreamer(game);
    }

    private static function ensureStageHook(game:*):void {
        var st:Stage = null;
        try {
            if (game != null && game.stage != null) {
                st = game.stage as Stage;
            }
        } catch (err:Error) {}
        if (st == null || _hookedStage == st) {
            return;
        }
        if (_hookedStage != null) {
            try { _hookedStage.removeEventListener(Event.ENTER_FRAME, onStageFrame); } catch (e1:Error) {}
            try { _hookedStage.removeEventListener(Event.EXIT_FRAME, onStageFrame); } catch (e2:Error) {}
        }
        _hookedStage = st;
        try { st.addEventListener(Event.ENTER_FRAME, onStageFrame, false, -1000, true); } catch (e3:Error) {}
        try { st.addEventListener(Event.EXIT_FRAME, onStageFrame, false, -1000, true); } catch (e4:Error) {}
    }

    private static function onStageFrame(e:Event):void {
        if (_instance == null || !_instance.enabled) return;
        var game:* = (Main.instance != null) ? Main.instance.getGame() : null;
        _instance.applyStreamer(game);
    }

    // =========================================================================
    // AQW Native litePreference Overrides (Hide Player Names + Hide Players)
    // =========================================================================

    private static function enableHidePlayersModule():void {
        var hidePlayers:Module = Modules.getModule("HidePlayers");
        if (hidePlayers != null && !hidePlayers.enabled) {
            Modules.enable("HidePlayers");
            _enabledHidePlayersForStreamer = true;
        }
    }

    private static function disableHidePlayersModule():void {
        if (_enabledHidePlayersForStreamer) {
            Modules.disable("HidePlayers");
            _enabledHidePlayersForStreamer = false;
        }
    }

    private static function applyLitePreferenceOverrides(game:*):void {
        try {
            if (game == null || game.litePreference == null || game.litePreference.data == null) return;
            var data:* = game.litePreference.data;
            if (data.dOptions == null) {
                data.dOptions = {};
            }
            var dOpts:* = data.dOptions;

            if (_savedLitePrefs == null) {
                _savedLitePrefs = {
                    bHideNames: Boolean(data.bHideNames),
                    bHidePlayers: Boolean(data.bHidePlayers),
                    bDisGround: Boolean(data.bDisGround),
                    bDisHealBubble: Boolean(data.bDisHealBubble),
                    hideGuild: Boolean(dOpts["hideGuild"]),
                    hideSelf: Boolean(dOpts["hideSelf"]),
                    showNames: Boolean(dOpts["showNames"]),
                    showShadows: Boolean(dOpts["showShadows"]),
                    groundSelf: Boolean(dOpts["groundSelf"])
                };
            }

            data.bHideNames = true;
            dOpts["hideGuild"] = true;
            dOpts["hideSelf"] = true;

            data.bHidePlayers = true;
            dOpts["showNames"] = false;
            dOpts["showShadows"] = false;

            data.bDisGround = true;
            dOpts["groundSelf"] = false;

            data.bDisHealBubble = true;
        } catch (err:Error) {}
    }

    private static function restoreLitePreferences(game:*):void {
        try {
            if (game == null || game.litePreference == null || game.litePreference.data == null) return;
            var data:* = game.litePreference.data;
            if (data.dOptions == null) {
                data.dOptions = {};
            }
            if (_savedLitePrefs != null) {
                data.bHideNames = _savedLitePrefs.bHideNames;
                data.bHidePlayers = _savedLitePrefs.bHidePlayers;
                data.bDisGround = _savedLitePrefs.bDisGround;
                data.bDisHealBubble = _savedLitePrefs.bDisHealBubble;
                data.dOptions["hideGuild"] = _savedLitePrefs.hideGuild;
                data.dOptions["hideSelf"] = _savedLitePrefs.hideSelf;
                data.dOptions["showNames"] = _savedLitePrefs.showNames;
                data.dOptions["showShadows"] = _savedLitePrefs.showShadows;
                data.dOptions["groundSelf"] = _savedLitePrefs.groundSelf;
                _savedLitePrefs = null;
                try {
                    game.litePreference.flush();
                } catch (flushErr:Error) {}
            }
            // Immediately unhide players, nameplates, pets, and ground items in the current room.
            if (game.world != null && game.world.avatars != null) {
                var myAvt:* = game.world.myAvatar;
                for (var id:* in game.world.avatars) {
                    var other:* = game.world.avatars[id];
                    if (other == null || other.pMC == null) continue;
                    if (other != myAvt) {
                        other.pMC.visible = true;
                        other.pMC.mouseEnabled = true;
                        other.pMC.mouseChildren = true;
                        if (other.pMC.mcChar != null) other.pMC.mcChar.visible = true;
                        if (other.pMC.pname != null) other.pMC.pname.visible = true;
                        if (other.pMC.shadow != null) other.pMC.shadow.visible = true;
                        if (other.petMC != null) other.petMC.visible = true;
                    }
                    if (other.pMC.cShadow != null) {
                        other.pMC.cShadow.visible = true;
                    }
                }
            }
            if (game.world != null && game.world.myAvatar != null &&
                game.world.myAvatar.pMC != null && game.world.myAvatar.pMC.pname != null) {
                game.world.myAvatar.pMC.pname.visible = true;
            }
        } catch (err:Error) {}
    }

    // =========================================================================
    // Sibling Overlay TextField Helpers (NativeFramesEnhancer pattern)
    // =========================================================================

    private static function applyTextOverlay(nativeField:TextField, overlayName:String, text:String):void {
        if (nativeField == null || nativeField.parent == null) return;
        var parent:DisplayObjectContainer = nativeField.parent;

        // Keep native TextField hidden so AQW writes can never flash a real username.
        if (nativeField.visible) {
            nativeField.visible = false;
        }

        var overlay:TextField = parent.getChildByName(overlayName) as TextField;
        if (overlay == null) {
            overlay = createOverlayField(overlayName, nativeField);
            try {
                var idx:int = parent.getChildIndex(nativeField);
                parent.addChildAt(overlay, idx + 1);
            } catch (addErr:Error) {
                parent.addChild(overlay);
            }
        }

        overlay.visible = true;
        overlay.x = nativeField.x;
        overlay.y = nativeField.y;
        overlay.width = nativeField.width;
        overlay.height = nativeField.height;
        if (overlay.textColor != nativeField.textColor) {
            overlay.textColor = nativeField.textColor;
        }
        if (overlay.text != text) {
            overlay.text = text;
        }
    }

    private static function clearTextOverlay(nativeField:TextField, overlayName:String):void {
        if (nativeField == null) return;
        if (nativeField.parent != null) {
            var overlay:TextField = nativeField.parent.getChildByName(overlayName) as TextField;
            if (overlay != null) {
                try {
                    nativeField.parent.removeChild(overlay);
                } catch (remErr:Error) {
                    overlay.visible = false;
                }
            }
        }
        nativeField.visible = true;
    }

    private static function hideTextField(nativeField:TextField, overlayName:String):void {
        if (nativeField == null) return;
        nativeField.visible = false;
        if (nativeField.parent != null) {
            var overlay:TextField = nativeField.parent.getChildByName(overlayName) as TextField;
            if (overlay != null) {
                overlay.visible = false;
                overlay.text = "";
            }
        }
    }

    private static function setNativeText(nativeField:TextField, overlayName:String, text:String):void {
        if (nativeField == null) return;
        for each (var entry:Object in _modifiedTextFields) {
            if (entry.field == nativeField) {
                nativeField.text = text;
                removeTextOverlay(nativeField, overlayName);
                return;
            }
        }
        _modifiedTextFields.push({field: nativeField, text: nativeField.text});
        nativeField.text = text;
        removeTextOverlay(nativeField, overlayName);
    }

    private static function removeTextOverlay(nativeField:TextField, overlayName:String):void {
        if (nativeField == null || nativeField.parent == null) return;
        var overlay:TextField = nativeField.parent.getChildByName(overlayName) as TextField;
        if (overlay != null) {
            try {
                nativeField.parent.removeChild(overlay);
            } catch (err:Error) {
                overlay.visible = false;
            }
        }
    }

    private static function createOverlayField(name:String, template:TextField):TextField {
        var field:TextField = new TextField();
        field.name = name;
        field.selectable = false;
        field.mouseEnabled = false;
        field.embedFonts = template.embedFonts;
        field.antiAliasType = template.antiAliasType;
        field.sharpness = template.sharpness;
        field.thickness = template.thickness;
        field.multiline = template.multiline;
        field.wordWrap = template.wordWrap;
        field.autoSize = template.autoSize;
        field.x = template.x;
        field.y = template.y;
        field.width = template.width;
        field.height = template.height;

        var srcFmt:TextFormat = null;
        try {
            if (template.length > 0) {
                srcFmt = template.getTextFormat(0, 1);
            }
        } catch (fmtErr:Error) {}
        if (srcFmt == null) {
            srcFmt = template.defaultTextFormat;
        }
        if (srcFmt != null) {
            var copyFmt:TextFormat = new TextFormat(
                srcFmt.font,
                srcFmt.size,
                template.textColor,
                srcFmt.bold,
                srcFmt.italic,
                srcFmt.underline,
                null,
                null,
                srcFmt.align,
                srcFmt.leftMargin,
                srcFmt.rightMargin,
                srcFmt.indent,
                srcFmt.leading
            );
            field.defaultTextFormat = copyFmt;
            field.setTextFormat(copyFmt);
        }
        try {
            if (template.filters != null && template.filters.length > 0) {
                field.filters = template.filters.concat();
            }
        } catch (fltErr:Error) {}
        return field;
    }

    // =========================================================================
    // Apply & Restore Visual Overlays
    // =========================================================================

    private function restoreVisuals(game:*):void {
        try {
            var targetStrName:TextField = (game != null && game.ui != null && game.ui.mcPortraitTarget != null)
                ? (game.ui.mcPortraitTarget.strName as TextField)
                : null;
            var avt:* = (game != null && game.world != null) ? game.world.myAvatar : null;
            var targetingSelf:Boolean = (avt != null && avt.target == avt);
            for each (var entry:Object in _modifiedTextFields) {
                if (entry.field != null) {
                    if (entry.field == targetStrName && !targetingSelf) {
                        continue;
                    }
                    entry.field.text = entry.text;
                }
            }
            _modifiedTextFields = [];

            if (avt != null && avt.pMC != null && avt.pMC.pname != null) {
                clearTextOverlay(avt.pMC.pname.ti as TextField, OVERLAY_TI);
                clearTextOverlay(avt.pMC.pname.tg as TextField, OVERLAY_TG);
            }

            if (game.world.avatars != null) {
                for each (var other:* in game.world.avatars) {
                    if (other == null || other == avt) continue;
                    if (other.pMC != null && other.pMC.pname != null) {
                        clearTextOverlay(other.pMC.pname.ti as TextField, OVERLAY_TI);
                        clearTextOverlay(other.pMC.pname.tg as TextField, OVERLAY_TG);
                    }
                }
            }

            if (game.ui != null) {
                if (game.ui.mcPortrait != null) {
                    clearTextOverlay(game.ui.mcPortrait.strName as TextField, OVERLAY_NAME);
                }
                if (game.ui.mcPortraitTarget != null) {
                    clearTextOverlay(game.ui.mcPortraitTarget.strName as TextField, OVERLAY_NAME);
                }
                if (game.ui.mcInterface != null) {
                    if (game.ui.mcInterface.t1 != null) game.ui.mcInterface.t1.visible = true;
                    if (game.ui.mcInterface.te != null) game.ui.mcInterface.te.visible = true;
                    if (game.ui.mcInterface.teGold != null) game.ui.mcInterface.teGold.visible = true;
                    if (game.ui.mcInterface.teCoins != null) game.ui.mcInterface.teCoins.visible = true;
                    if (game.ui.mcInterface.strGold != null) game.ui.mcInterface.strGold.visible = true;
                    if (game.ui.mcInterface.strCoins != null) game.ui.mcInterface.strCoins.visible = true;
                    if (game.ui.mcInterface.txtGold != null) game.ui.mcInterface.txtGold.visible = true;
                    if (game.ui.mcInterface.txtCoins != null) game.ui.mcInterface.txtCoins.visible = true;
                    if (game.ui.mcInterface.areaList != null && game.ui.mcInterface.areaList.title != null) {
                        clearTextOverlay(game.ui.mcInterface.areaList.title.t1 as TextField, OVERLAY_AREA);
                    }
                }
            }
        } catch (err:Error) {}
    }

    private function applyStreamer(game:*):void {
        if (!game || !game.world) return;

        var avt:* = game.world.myAvatar;
        var className:String = getClassDisplayName(avt);

        // Keep AQW's native name visibility behavior, but replace our displayed name.
        if (avt != null && avt.pMC != null && avt.pMC.pname != null) {
            setNativeText(avt.pMC.pname.ti as TextField, OVERLAY_TI, className);
            setNativeText(avt.pMC.pname.tg as TextField, OVERLAY_TG, "");
        }

        // Hide any stale name overlays on other players; HidePlayers handles their visuals.
        if (game.world.avatars != null) {
            for each (var other:* in game.world.avatars) {
                if (other == null || other == avt || other.pMC == null) continue;
                if (other.pMC.pname != null) {
                    hideTextField(other.pMC.pname.ti as TextField, OVERLAY_TI);
                    hideTextField(other.pMC.pname.tg as TextField, OVERLAY_TG);
                }
            }
        }

        // 3. Player unit frames & map/gold interface.
        if (game.ui != null) {
            if (game.ui.mcPortrait != null) {
                var selfNameField:TextField = game.ui.mcPortrait.strName as TextField;
                setNativeText(selfNameField, OVERLAY_NAME, className);
            }

            if (game.ui.mcPortraitTarget != null) {
                var targetField:TextField = game.ui.mcPortraitTarget.strName as TextField;
                var target:* = (avt != null) ? avt.target : null;
                if (target == avt) {
                    setNativeText(targetField, OVERLAY_NAME, className);
                } else if (isPlayerTarget(avt, target)) {
                    hideTextField(targetField, OVERLAY_NAME);
                } else {
                    clearTextOverlay(targetField, OVERLAY_NAME);
                }
            }

            if (game.ui.mcInterface != null) {
                if (game.ui.mcInterface.teGold != null) game.ui.mcInterface.teGold.visible = false;
                if (game.ui.mcInterface.teCoins != null) game.ui.mcInterface.teCoins.visible = false;
                if (game.ui.mcInterface.strGold != null) game.ui.mcInterface.strGold.visible = false;
                if (game.ui.mcInterface.strCoins != null) game.ui.mcInterface.strCoins.visible = false;
                if (game.ui.mcInterface.txtGold != null) game.ui.mcInterface.txtGold.visible = false;
                if (game.ui.mcInterface.txtCoins != null) game.ui.mcInterface.txtCoins.visible = false;
                if (game.ui.mcInterface.t1 != null) game.ui.mcInterface.t1.visible = false;
                if (game.ui.mcInterface.te != null) game.ui.mcInterface.te.visible = false;

                if (game.ui.mcInterface.areaList != null && game.ui.mcInterface.areaList.title != null) {
                    var areaField:TextField = game.ui.mcInterface.areaList.title.t1 as TextField;
                    var rawMap:String = game.world.strMapName != null ? String(game.world.strMapName) : "";
                    if (rawMap.length > 0 && rawMap != "null") {
                        var dashIdx:int = rawMap.indexOf("-");
                        var mapOnly:String = (dashIdx > 0) ? rawMap.substr(0, dashIdx) : rawMap;
                        var cleanMap:String = mapOnly.charAt(0).toUpperCase() + mapOnly.substr(1).toLowerCase();
                        applyTextOverlay(areaField, OVERLAY_AREA, cleanMap);
                    }
                }
            }
        }
    }
}
}
