package skua {
import flash.display.DisplayObject;
import flash.display.Loader;
import flash.display.LoaderInfo;
import flash.display.MovieClip;
import flash.display.Stage;
import flash.display.StageAlign;
import flash.display.StageScaleMode;
import flash.events.Event;
import flash.events.IOErrorEvent;
import flash.events.KeyboardEvent;
import flash.events.MouseEvent;
import flash.events.SecurityErrorEvent;
import flash.events.TimerEvent;
import flash.net.URLLoader;
import flash.net.URLRequest;
import flash.system.ApplicationDomain;
import flash.system.LoaderContext;
import flash.system.Security;
import flash.text.TextField;
import flash.utils.Timer;
import flash.utils.getQualifiedClassName;

import skua.api.Auras;
import skua.api.Server;
import skua.api.Skills;
import skua.module.ModalMC;
import skua.module.Modules;
import skua.util.SFSEvent;

[SWF(frameRate="24", backgroundColor="#000000", width="958", height="550")]
public class Main extends MovieClip {
    public static var instance:Main;
    private static var _gameClass:Class;
    private static var _handler:*;

    public var game:*;
    public var external:Externalizer;
    private var sURL:String = 'https://game.aq.com/game/';
    private var versionUrl:String = (sURL + 'api/data/gameversion');
    private var loginURL:String = (sURL + 'api/login/now');
    private var sFile:String;
    private var isEU:Boolean;
    private var urlLoader:URLLoader;
    private var vars:Object;
    private var loader:Loader;
    private var _versionRetries:int = 0;
    private var _gameSwfRetries:int = 0;
    private static const MAX_LOAD_RETRIES:int = 5;
    private var sTitle:String = '<font color="#FDAF2D">AURAS!!!</font>';
    private var stg:Stage;
    private var gameDomain:ApplicationDomain;
    private var packetClient:*;
    private var packetDebug:Boolean;

    public function Main() {
        String.prototype.trim = function():String {
            var s:String = String(this);
            return s.replace(/^\s+|\s+$/g, "");
        };

        Main.instance = this;

        if (stage) this.init();
        else addEventListener(Event.ADDED_TO_STAGE, this.init);
    }

    public static function loadGame():void {
        Main.instance.onAddedToStage();
        Main.instance.external.call('pre-load');
    }

    private function init(e:Event = null):void {
        removeEventListener(Event.ADDED_TO_STAGE, this.init);
        this.external = new Externalizer();
        this.external.init(this);
    }

    private function onAddedToStage():void {
        Security.allowDomain('*');
        this._versionRetries = 0;
        this.loadVersion();
    }

    private function loadVersion():void {
        this.urlLoader = new URLLoader();
        this.urlLoader.addEventListener(Event.COMPLETE, this.onDataComplete);
        this.urlLoader.addEventListener(IOErrorEvent.IO_ERROR, this.onVersionLoadError);
        this.urlLoader.addEventListener(SecurityErrorEvent.SECURITY_ERROR, this.onVersionLoadError);
        this.urlLoader.load(new URLRequest(this.versionUrl));
    }

    private function onVersionLoadError(event:Event):void {
        this.urlLoader.removeEventListener(Event.COMPLETE, this.onDataComplete);
        this.urlLoader.removeEventListener(IOErrorEvent.IO_ERROR, this.onVersionLoadError);
        this.urlLoader.removeEventListener(SecurityErrorEvent.SECURITY_ERROR, this.onVersionLoadError);
        if (this._versionRetries++ < MAX_LOAD_RETRIES) {
            var retryTimer:Timer = new Timer(1500, 1);
            retryTimer.addEventListener(TimerEvent.TIMER_COMPLETE, function(e:TimerEvent):void {
                retryTimer.removeEventListener(TimerEvent.TIMER_COMPLETE, arguments.callee);
                loadVersion();
            });
            retryTimer.start();
        }
    }

    private function onDataComplete(event:Event):void {
        this.urlLoader.removeEventListener(Event.COMPLETE, this.onDataComplete);
        this.urlLoader.removeEventListener(IOErrorEvent.IO_ERROR, this.onVersionLoadError);
        this.urlLoader.removeEventListener(SecurityErrorEvent.SECURITY_ERROR, this.onVersionLoadError);
        this.vars = JSON.parse(event.target.data);
        this.sFile = ((this.vars.sFile + '?ver=') + Math.random());
        this._gameSwfRetries = 0;
        this.loadGame();
    }

    private function loadGame():void {
        this.loader = new Loader();
        this.loader.contentLoaderInfo.addEventListener(Event.COMPLETE, this.onComplete);
        this.loader.contentLoaderInfo.addEventListener(IOErrorEvent.IO_ERROR, this.onGameSwfLoadError);
        this.loader.contentLoaderInfo.addEventListener(SecurityErrorEvent.SECURITY_ERROR, this.onGameSwfLoadError);
        this.loader.load(new URLRequest(this.sURL + 'gamefiles/' + this.sFile));
    }

    private function onGameSwfLoadError(event:Event):void {
        this.loader.contentLoaderInfo.removeEventListener(Event.COMPLETE, this.onComplete);
        this.loader.contentLoaderInfo.removeEventListener(IOErrorEvent.IO_ERROR, this.onGameSwfLoadError);
        this.loader.contentLoaderInfo.removeEventListener(SecurityErrorEvent.SECURITY_ERROR, this.onGameSwfLoadError);
        if (this._gameSwfRetries++ < MAX_LOAD_RETRIES) {
            var retryTimer:Timer = new Timer(1500, 1);
            retryTimer.addEventListener(TimerEvent.TIMER_COMPLETE, function(e:TimerEvent):void {
                retryTimer.removeEventListener(TimerEvent.TIMER_COMPLETE, arguments.callee);
                loadGame();
            });
            retryTimer.start();
        }
    }

    private function onComplete(event:Event):void {
        this.loader.contentLoaderInfo.removeEventListener(Event.COMPLETE, this.onComplete);
        this.loader.contentLoaderInfo.removeEventListener(IOErrorEvent.IO_ERROR, this.onGameSwfLoadError);
        this.loader.contentLoaderInfo.removeEventListener(SecurityErrorEvent.SECURITY_ERROR, this.onGameSwfLoadError);

        this.stopPacketCapture();
        if (this.game) {
            this.game.removeEventListener(Event.REMOVED_FROM_STAGE, this.onGameRemoved);
            if (this.game.sfc) {
                this.game.sfc.removeEventListener(SFSEvent.onExtensionResponse, this.onExtensionResponse);
                this.game.sfc.removeEventListener(SFSEvent.onConnectionLost, this.onConnectionLost);
            }
        }

        this.stg = stage;
        this.stg.removeChildAt(0);
        this.game = this.stg.addChild(this.loader.content);
        this.stg.scaleMode = StageScaleMode.SHOW_ALL;
        this.stg.align = StageAlign.TOP;

        for (var param:String in root.loaderInfo.parameters) {
            this.game.params[param] = root.loaderInfo.parameters[param];
        }

        this.game.params.vars = this.vars;
        this.game.params.sURL = this.sURL;
        this.game.params.sBG = (this.vars && this.vars.sBG) ? this.vars.sBG : 'Generic2.swf';
        this.game.params.sTitle = this.sTitle;
        this.game.params.isEU = this.isEU;
        this.game.params.loginURL = this.loginURL;

        this.game.addEventListener(MouseEvent.CLICK,this.onGameClick);
        this.game.addEventListener(Event.REMOVED_FROM_STAGE, this.onGameRemoved);
        this.game.sfc.addEventListener(SFSEvent.onExtensionResponse, this.onExtensionResponsePre, false, 1000, true);
        this.game.sfc.addEventListener(SFSEvent.onExtensionResponse, this.onExtensionResponse);
        this.game.sfc.addEventListener(SFSEvent.onConnectionLost, this.onConnectionLost);
        this.gameDomain = LoaderInfo(event.target).applicationDomain;
        catchPackets();

        Modules.init();
        this.stg.addEventListener(Event.ENTER_FRAME, Modules.handleFrame);
        this.stg.addEventListener(Event.ENTER_FRAME, this.monitorServerList);

        this.game.stage.addEventListener(KeyboardEvent.KEY_DOWN, this.key_StageGame);
        this.game.stage.addEventListener(MouseEvent.CLICK, this.onSkillBarClickCapture, true, 1000, true);
        this.game.stage.addEventListener(KeyboardEvent.KEY_DOWN, this.onSkillKeyCapture, true, 1000, true);
        
        Auras.initialize();
        
        this.external.call('loaded');
    }

    public function onExtensionResponse(packet:*):void {
        this.external.call('pext', JSON.stringify(packet));
    }

    private function onExtensionResponsePre(packet:*):void {
        try {
            if (packet == null || packet.params == null || packet.params.type != "json") {
                return;
            }
            var d:* = packet.params.dataObj;
            if (d == null || d.cmd != "ct" || !(d.anims is Array)) {
                return;
            }
            if (this.game == null || this.game.world == null || this.game.world.myAvatar == null) {
                return;
            }
            var anims:Array = d.anims as Array;
            for (var i:int = 0; i < anims.length; i++) {
                var a:* = anims[i];
                if (a != null && a.cInf != null) {
                    Skills.clearSpFXQueueForTag(String(a.cInf));
                }
            }
        } catch (err:Error) {}
    }

    public function onConnectionLost(event:*):void {
        this.external.call('connectionLost');
    }

    private function onSkillBarClickCapture(event:MouseEvent):void {
        if (event == null || event.target == null || this.game == null || this.game.ui == null || this.game.ui.mcInterface == null) {
            return;
        }
        var actBar:* = this.game.ui.mcInterface.actBar;
        if (actBar == null) {
            return;
        }
        var cur:* = event.target;
        while (cur != null && cur != this.game && cur != this.stg) {
            if (cur == actBar) {
                Skills.clearSelfSpFXQueue();
                return;
            }
            cur = cur.parent;
        }
    }

    private function onSkillKeyCapture(event:KeyboardEvent):void {
        if (event == null || this.game == null || this.game.stage == null) {
            return;
        }
        if (this.game.stage.focus is TextField) {
            return;
        }
        var k:uint = event.keyCode;
        if ((k >= 49 && k <= 54) || (k >= 97 && k <= 102)) {
            Skills.clearSelfSpFXQueue();
        }
    }

    private function onGameClick(event:MouseEvent) : void
    {
        if (event == null || event.target == null)
                return;
        var targetName:String = (event.target.name != null) ? String(event.target.name) : "";
        var parentName:String = (event.target.parent != null && event.target.parent.name != null) ? String(event.target.parent.name) : "";
        var className:String = (event.target.parent != null) ? getQualifiedClassName(event.target.parent) : "";

        if (targetName == "btnLogout" || targetName == "btnLogoutFB") {
            this.external.call("userIntentionalAction", "logout");
            return;
        }

        if (targetName == "btnChange" && (className.indexOf("mcOption") > -1 || parentName == "mcOption")) {
            this.external.call("userIntentionalAction", "changeServer");
            return;
        }

        var qTarget:* = event.target;
        while (qTarget != null && qTarget != this.game && qTarget != this.stg) {
            if (qTarget.name == "btnLeftQual" || qTarget.name == "btnRightQual") {
                if (this.game && this.game.userPreference && this.game.userPreference.data && this.game.userPreference.data.quality) {
                    this.external.call("stageQualityChanged", String(this.game.userPreference.data.quality));
                }
                return;
            }
            qTarget = qTarget.parent;
        }

        var p:* = event.target.parent;
        while (p != null) {
            if (p.name == "iList") {
                this.external.call("userIntentionalAction", "selectServer");
                break;
            }
            if (p == this.game || p == this.stg) break;
            p = p.parent;
        }

        switch(event.target.name)
        {
            case "btCharPage":
                this.external.call("openWebsite","https://account.aq.com/CharPage?id=" + event.target.parent.txtUserName.text);
                return;
            case "btnWiki":
                if (event.target.parent.parent.parent.name == "qRewardPrev") {
                    this.external.call("openWebsite", "https://aqwwiki.wikidot.com/" + instance.game.ui.getChildByName("qRewardPrev").cnt.strTitle.text);
                } else if (className.indexOf("LPFFrameItemPreview") > -1) {
                    this.external.call("openWebsite","https://aqwwiki.wikidot.com/" + event.target.parent.tInfo.getLineText(0));
                } else if (className.indexOf("LPFFrameHousePreview") > -1) {
                    this.external.call("openWebsite","https://aqwwiki.wikidot.com/" + instance.game.ui.mcPopup.getChildByName("mcInventory").previewPanel.frames[3].mc.tInfo.getLineText(0));
                } else if (className.indexOf("mcQFrame") > -1) {
                    this.external.call("openWebsite","https://cse.google.com/cse?oe=utf8&ie=utf8&source=uds&safe=active&sort=&cx=015511893259151479029:wctfduricyy&start=0#gsc.tab=0&gsc.q=" + instance.game.getInstanceFromModalStack("QFrameMC").qData.sName);
                }
                return;
            case "hit":
                if (className.indexOf("cProto") > -1 && event.target.parent.ti.text.toLowerCase() == "wiki monster") {
                    this.external.call("openWebsite", "https://aqwwiki.wikidot.com/" + instance.game.world.myAvatar.target.objData.strMonName || "monsters");
                }
                return;
            default:
                return;
        }
    }


    private var _policyFilesLoaded:Boolean = false;

    private function monitorServerList(event:Event):void {
        if (this._policyFilesLoaded || !this.game) return;

        try {
            var hasServers:Boolean = false;
            if (this.game.serialCmd && this.game.serialCmd.servers) {
                var servers:Array = this.game.serialCmd.servers as Array;
                if (servers && servers.length > 0) {
                    hasServers = true;
                }
            }
            if (!hasServers && this.game.mcLogin && this.game.mcLogin.sl && this.game.mcLogin.sl.iList) {
                var iList:* = this.game.mcLogin.sl.iList;
                if (iList && iList.numChildren > 0) {
                    hasServers = true;
                }
            }

            if (hasServers) {
                this._policyFilesLoaded = true;
                Server.loadPolicyFiles();
            }
        } catch (e:Error) {}
    }

    public function key_StageGame(kbArgs:KeyboardEvent):void {
        if (!this.game || !this.game.world || !this.game.stage || !this.game.litePreference || !this.game.litePreference.data || !this.game.litePreference.data.keys) {
            return;
        }
        if (!(kbArgs.target is TextField || kbArgs.currentTarget is TextField)) {
            if (kbArgs.keyCode == this.game.litePreference.data.keys['Bank']) {
                if (this.game.stage.focus == null || (this.game.stage.focus != null && !('text' in this.game.stage.focus))) {
                    this.game.world.toggleBank();
                }
            }
        }
    }

    public function getGame():* {
        return this.game;
    }

    public function getExternal():Externalizer {
        return this.external;
    }

    public static function getGameObject(path:String):String {
        var obj:* = _getObjectS(instance.game, path);
        return JSON.stringify(obj);
    }


    /**
     * Several game values in one call, as a JSON array in the order of the paths. A call costs far more than reading
     * a value, so pollers read together what they need. A path that can't be read gives null.
     */
    public static function getGameObjects(...paths):String {
        var values:Array = [];
        for each (var path:String in paths) {
            try {
                var value:* = _getObjectS(instance.game, path);
                values.push(value === undefined ? null : value);
            } catch (ex:Error) {
                values.push(null);
            }
        }
        return JSON.stringify(values);
    }

    /**
     * A big list as "stamp|JSON", or "=" when its stamp is still the given one. Writing the whole bank or quest list as
     * JSON takes many milliseconds of the game's only thread; the stamp reads just the fields that can change.
     * An empty answer means the stamp could not be made.
     */
    public static function getListIfChanged(path:String, kind:String, stamp:String):String {
        try {
            var list:* = _getObjectS(instance.game, path);
            if (list == null) return '-|null'; // nothing there is an answer too, not a failure
            var now:String = kind == 'quests' ? questsStamp(list) : itemsStamp(list);
            if (now == stamp) return '=';
            return now + '|' + JSON.stringify(list);
        } catch (ex:Error) {
        }
        return '';
    }

    private static var _hashA:int;
    private static var _hashB:int;

    private static function mix(value:*):void {
        var n:int;
        if (value is String) {
            var text:String = value;
            n = text.length + 1;
            for (var i:int = 0; i < text.length; i++) n = n * 31 + text.charCodeAt(i);
        } else {
            n = value == null ? -7 : int(value);
        }
        _hashA = _hashA * 31 + n;
        _hashB = (_hashB ^ n) * 16777619;
    }

    private static function itemsStamp(list:*):String {
        _hashA = 17;
        _hashB = -2128831035;
        var count:int = 0;
        for each (var item:* in list) {
            count++;
            if (item == null) {
                mix(null);
                continue;
            }
            mix(item.ItemID);
            mix(item.CharItemID);
            mix(item.iQty);
            mix(item.iStk);
            mix(item.bEquip);
            mix(item.bWear);
            mix(item.iLvl);
            mix(item.EnhLvl);
            mix(item.EnhPatternID);
            mix(item.ProcID);
        }
        return count + '.' + _hashA + '.' + _hashB;
    }

    private static function questsStamp(tree:*):String {
        _hashA = 17;
        _hashB = -2128831035;
        var count:int = 0;
        for each (var quest:* in tree) {
            count++;
            if (quest == null) {
                mix(null);
                continue;
            }
            mix(quest.QuestID);
            mix(quest.status);
            mix(quest.iSlot);
            mix(quest.iValue);
            mix(quest.oItems != null);
            mix(quest.oReqd != null);
            mix(quest.oRewards != null);
            mix(quest.reward == null ? -1 : quest.reward.length);
            for each (var need:* in quest.turnin) {
                mix(need.ItemID);
                mix(need.iQty);
            }
        }
        return count + '.' + _hashA + '.' + _hashB;
    }

    private static function getProperties(obj:*):String {
        var p:*;
        var res:String = '';
        var val:String;
        var prop:String;
        for (p in obj) {
            prop = String(p);
            if (prop && prop !== '' && prop !== ' ') {
                val = String(obj[p]);
                res += prop + ': ' + val + ', ';
            }
        }
        res = res.substr(0, res.length - 2);
        return res;
    }

    public static function getGameObjectS(path:String):String {
        if (_gameClass == null) {
            _gameClass = instance.gameDomain.getDefinition(getQualifiedClassName(instance.game)) as Class;
        }
        var obj:* = _getObjectS(_gameClass, path);
        return JSON.stringify(obj);
    }

    public static function getGameObjectKey(path:String, key:String):String {
        var obj:* = _getObjectS(instance.game, path);
        var obj2:* = obj[key];
        return (JSON.stringify(obj2));
    }

    public static function setGameObject(path:String, value:*):void {
        var parts:Array = path.split('.');
        var varName:String = parts.pop();
        var obj:* = _getObjectA(instance.game, parts);
        obj[varName] = value;
    }

    public static function setGameObjectKey(path:String, key:String, value:*):void {
        var parts:Array = path.split('.');
        var obj:* = _getObjectA(instance.game, parts);
        obj[key] = value;
    }

    public static function syncStageQuality(prefQuality:String, runtimeQuality:String, flushPref:Boolean):void {
        try {
            if (instance.game == null) {
                return;
            }

            var prefChanged:Boolean = false;
            if (instance.game.userPreference != null && instance.game.userPreference.data != null && prefQuality != null && prefQuality.length > 0) {
                prefChanged = instance.game.userPreference.data.quality != prefQuality;
                if (prefChanged) {
                    instance.game.userPreference.data.quality = prefQuality;
                    if (flushPref) {
                        try {
                            instance.game.userPreference.flush();
                        } catch (flushEx:Error) {}
                    }
                }
            }

            if (instance.game.stage != null && runtimeQuality != null && runtimeQuality.length > 0) {
                if (runtimeQuality == "AUTO") {
                    if (prefChanged || String(instance.game.stage.quality).toLowerCase() == "low") {
                        instance.game.stage.quality = "HIGH";
                    }
                } else {
                    instance.game.stage.quality = runtimeQuality;
                }
            }

            if (prefChanged && instance.game.mcO != null) {
                if (instance.game.mcO.stage == null) {
                    instance.game.mcO = null;
                } else if ("mcVis" in instance.game.mcO && instance.game.mcO.mcVis != null && "txtQuality" in instance.game.mcO.mcVis && instance.game.mcO.mcVis.txtQuality != null) {
                    instance.game.mcO.mcVis.txtQuality.text = prefQuality;
                }
            }
        } catch (ex:Error) {}
    }

    public static function syncRenderState(fps:Number, volume:Number, prefQuality:String, runtimeQuality:String, flushPref:Boolean):Boolean {
        try {
            if (instance.game == null || instance.game.stage == null) {
                return false;
            }

            // Raise frame rate immediately when leaving headless/throttled mode so rendering resumes on the next tick.
            if (fps > 2) {
                instance.game.stage.frameRate = fps;
            }

            syncStageQuality(prefQuality, runtimeQuality, flushPref);

            if (volume >= 0) {
                try {
                    var mixer:* = _getObjectA(instance.game, ["world", "rootClass", "mixer"]);
                    if (mixer != null && mixer.soundTransform != null) {
                        var st:* = mixer.soundTransform;
                        st.volume = volume;
                        try {
                            mixer.soundTransform = st;
                        } catch (assignEx:Error) {}
                    }
                } catch (volEx:Error) {}
            }

            if (fps > 0 && fps <= 2) {
                instance.game.stage.frameRate = fps;
            }

            return true;
        } catch (ex:Error) {}
        return false;
    }

    public static function getArrayObject(path:String, index:int):String {
        var obj:* = _getObjectS(instance.game, path);
        return JSON.stringify(obj[index]);
    }

    public static function setArrayObject(path:String, index:int, value:*):void {
        var obj:* = _getObjectS(instance.game, path);
        obj[index] = value;
    }

    public static function callGameFunction(path:String, ...args):String {
        var parts:Array = path.split('.');
        var funcName:String = parts.pop();
        var obj:* = _getObjectA(instance.game, parts);
        var func:Function = obj[funcName] as Function;
        return JSON.stringify(func.apply(null, args));
    }

    public static function callGameFunction0(path:String):String {
        var parts:Array = path.split('.');
        var funcName:String = parts.pop();
        var obj:* = _getObjectA(instance.game, parts);
        var func:Function = obj[funcName] as Function;
        return JSON.stringify(func.apply());
    }

    public static function selectArrayObjects(path:String, selector:String):String {
        var obj:* = _getObjectS(instance.game, path);
        if (!(obj is Array)) {
            instance.external.debug('selectArrayObjects target is not an array');
            return '';
        }
        var array:Array = obj as Array;
        var nArray:Array = [];
        for (var j:int = 0; j < array.length; j++) {
            nArray.push(_getObjectS(array[j], selector));
        }
        return JSON.stringify(nArray);
    }

    public static function _getObjectS(root:*, path:String):* {
        return _getObjectA(root, path.split('.'));
    }

    public static function _getObjectA(root:*, parts:Array):* {
        var obj:* = root;
        for (var i:int = 0; i < parts.length; i++) {
            if (obj == null) return null;
            obj = obj[parts[i]];
        }
        return obj;
    }

    public static function isNull(path:String):String {
        try {
            return (_getObjectS(instance.game, path) == null).toString();
        } catch (ex:Error) {
        }
        return 'true';
    }

    public static function isTrue():String {
        return true.toString();
    }

    public static function injectScript(uri:String):void {
        var ploader:Loader = new Loader();
        ploader.contentLoaderInfo.addEventListener(Event.COMPLETE, onScriptLoaded);
        var context:LoaderContext = new LoaderContext();
        context.allowCodeImport = true;
        ploader.load(new URLRequest(uri), context);
    }

    private static function onScriptLoaded(event:Event):void {
        try {
            var obj:* = LoaderInfo(event.target).loader.content;
            obj.run(instance);
        } catch (ex:Error) {
            instance.external.debug('Error while running injection: ' + ex);
        }
    }

    public static function catchPackets():void {
        if (!instance.game || !instance.game.sfc) return;
        if (instance.packetClient != instance.game.sfc) {
            instance.stopPacketCapture();
            instance.packetClient = instance.game.sfc;
            instance.packetDebug = instance.packetClient.debug;
            instance.packetClient.addEventListener(SFSEvent.onDebugMessage, packetReceived);
            instance.stg.addEventListener(Event.ENTER_FRAME, instance.maintainPacketCapture);
        }
        instance.packetClient.debug = true;
    }

    private function maintainPacketCapture(event:Event):void {
        // The game packet logger disables debug when it closes.
        catchPackets();
    }

    private function stopPacketCapture():void {
        if (this.stg) this.stg.removeEventListener(Event.ENTER_FRAME, this.maintainPacketCapture);
        if (this.packetClient) {
            this.packetClient.removeEventListener(SFSEvent.onDebugMessage, packetReceived);
            this.packetClient.debug = this.packetDebug;
            this.packetClient = null;
        }
    }

    private function onGameRemoved(event:Event):void {
        if (event.target == this.game) {
            this._policyFilesLoaded = false;
            this.stopPacketCapture();
            if (this.game && this.game.sfc) {
                this.game.sfc.removeEventListener(SFSEvent.onExtensionResponse, this.onExtensionResponse);
                this.game.sfc.removeEventListener(SFSEvent.onConnectionLost, this.onConnectionLost);
            }
        }
    }

    public static function sendClientPacket(packet:String, type:String):void {
        if (_handler == null) {
            var cls:Class = Class(instance.gameDomain.getDefinition('it.gotoandplay.smartfoxserver.handlers.ExtHandler'));
            _handler = new cls(instance.game.sfc);
        }
        switch (type) {
            case 'xml':
                xmlReceived(packet);
                break;
            case 'json':
                jsonReceived(packet);
                break;
            case 'str':
                strReceived(packet);
                break;
            default:
                instance.external.debug('Invalid packet type.');
        }
    }

    public static function xmlReceived(packet:String):void {
        _handler.handleMessage(new XML(packet), 'xml');
    }

    public static function jsonReceived(packet:String):void {
        _handler.handleMessage(JSON.parse(packet)['b'], 'json');
    }

    public static function strReceived(packet:String):void {
        var array:Array = packet.substr(1, packet.length - 2).split('%');
        _handler.handleMessage(array.splice(1, array.length - 1), 'str');
    }

    public static function packetReceived(packet:*):void {
        var message:String = packet.params.message;
        if (message.indexOf('[Sending - STR]: %xt%zm%') == 0) {
            instance.external.call('packet', message.substr('[Sending - STR]: '.length).replace(/^\s+|\s+$/g, ''));
        } else if (message.indexOf("Already have a full stack") > -1 || message.indexOf("Item already in your Bank") > -1) {
            // The only thing the host reads from this stream. Every server packet already reaches it through "pext",
            // so forwarding all of them again just doubled the bridge traffic.
            instance.external.call("packetFromServer",processPacket(message));
        }
    }

    private static function processPacket(param1:String) : String
    {
        var _loc2_:int = 0;
        param1 = param1.replace("[Sending - STR]: ", "");
        param1 = param1.replace("[ RECEIVED ]: ", "");
        param1 = param1.replace("[Sending]: ", "");
        if(param1.indexOf(", (len: ") > -1)
        {
            _loc2_ = param1.indexOf(", (len: ");
            param1 = param1.slice(0,_loc2_);
        }
        return param1;
    }
}
}
