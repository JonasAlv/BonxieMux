package skua.api {
import flash.display.BitmapData;
import flash.display.DisplayObject;
import flash.display.Loader;
import flash.display.MovieClip;
import flash.events.Event;
import flash.events.IOErrorEvent;
import flash.events.SecurityErrorEvent;
import flash.geom.Matrix;
import flash.geom.Rectangle;
import flash.net.URLRequest;
import flash.system.ApplicationDomain;
import flash.system.LoaderContext;
import flash.utils.ByteArray;
import flash.utils.Dictionary;

import skua.Main;

public class ItemPreview {

    private static const PREVIEW_SIZE:int = 512;
    private static const MAX_DOMAIN_CACHE:int = 40;
    private static const B64_CHARS:String = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

    private static var _domainCache:Object = {};
    private static var _domainOrder:Array = [];

    public static function requestItemPreview(
        requestId:String,
        sFile:String,
        sLink:String,
        sES:String,
        sType:String,
        sIcon:String
    ):void {
        try {
            var game:* = Main.instance.getGame();
            if (game == null || game.world == null) {
                reply(requestId, "");
                return;
            }

            var es:String = sES != null ? sES : "";
            var file:String = sFile != null ? sFile : "";
            var link:String = sLink != null ? sLink : "";
            var typeLower:String = sType != null ? sType.toLowerCase() : "";
            var icon:String = sIcon != null ? sIcon : "";

            // Built-in icon items (Enhancements, Necklaces, or items without a .swf file)
            if (typeLower == "enhancement" || es == "am" || file == "" || file.toLowerCase().indexOf(".swf") == -1) {
                var iconDisp:DisplayObject = createIconDisplay(game, file, icon, typeLower);
                if (iconDisp != null) {
                    reply(requestId, renderDisplayToBase64(iconDisp));
                } else {
                    reply(requestId, "");
                }
                return;
            }

            var basePath:String = String(game.getFilePath());
            var url:String;
            var resolvedLink:String = link;
            var mode:String = "normal";

            if (es == "ar" || es == "co") {
                var gender:String = "M";
                if (game.world.myAvatar != null && game.world.myAvatar.objData != null && game.world.myAvatar.objData.strGender != null) {
                    gender = String(game.world.myAvatar.objData.strGender);
                }
                url = basePath + "classes/" + gender + "/" + file;
                mode = "armor";
            } else if (es == "ho") {
                var noExt:String = file.length > 4 ? file.substring(0, file.length - 4) : file;
                var slashIdx:int = file.lastIndexOf("/") + 1;
                resolvedLink = noExt.substr(slashIdx).split("-").join("_") + "_preview";
                url = basePath + "maps/" + noExt + "_preview.swf";
            } else {
                url = basePath + file;
            }

            var cachedDomain:ApplicationDomain = _domainCache[url] as ApplicationDomain;
            if (cachedDomain != null) {
                renderFromDomain(requestId, game, cachedDomain, resolvedLink, mode);
                return;
            }

            var loader:Loader = new Loader();
            var cleanup:Function = null;
            var onComplete:Function = function(e:Event):void {
                cleanup();
                var dom:ApplicationDomain = loader.contentLoaderInfo.applicationDomain;
                cacheDomain(url, dom);
                renderFromDomain(requestId, game, dom, resolvedLink, mode);
            };
            var onError:Function = function(e:Event):void {
                cleanup();
                reply(requestId, "");
            };
            cleanup = function():void {
                loader.contentLoaderInfo.removeEventListener(Event.COMPLETE, onComplete);
                loader.contentLoaderInfo.removeEventListener(IOErrorEvent.IO_ERROR, onError);
                loader.contentLoaderInfo.removeEventListener(SecurityErrorEvent.SECURITY_ERROR, onError);
            };

            var gameDomain:ApplicationDomain = ApplicationDomain.currentDomain;
            try {
                if (game.loaderInfo != null && game.loaderInfo.applicationDomain != null) {
                    gameDomain = game.loaderInfo.applicationDomain;
                }
            } catch (domErr:Error) {
            }

            loader.contentLoaderInfo.addEventListener(Event.COMPLETE, onComplete);
            loader.contentLoaderInfo.addEventListener(IOErrorEvent.IO_ERROR, onError);
            loader.contentLoaderInfo.addEventListener(SecurityErrorEvent.SECURITY_ERROR, onError);
            loader.load(new URLRequest(url), new LoaderContext(false, new ApplicationDomain(gameDomain)));
        } catch (err:Error) {
            reply(requestId, "");
        }
    }

    private static function createSetPreviewMC(game:*, spec:Object):Object {
        var gameDomain:ApplicationDomain = ApplicationDomain.currentDomain;
        try {
            if (game.loaderInfo != null && game.loaderInfo.applicationDomain != null) {
                gameDomain = game.loaderInfo.applicationDomain;
            }
        } catch (domErr:Error) {
        }

        var avtMcClass:Class = gameDomain.hasDefinition("AvatarMC") ? gameDomain.getDefinition("AvatarMC") as Class : null;
        var avtClass:Class = gameDomain.hasDefinition("Avatar") ? gameDomain.getDefinition("Avatar") as Class : null;
        if (avtMcClass == null || avtClass == null) {
            return null;
        }

        var previewMC:* = new avtMcClass();
        var avt:* = new avtClass(game);
        avt.isCharPage = true;
        avt.objData = game.copyObj(game.world.myAvatar.objData);
        if (game.world.myAvatar.dataLeaf != null) {
            avt.dataLeaf = game.copyObj(game.world.myAvatar.dataLeaf);
        } else {
            avt.dataLeaf = {};
        }
        if (spec.gender != null && spec.gender != "") {
            avt.objData.strGender = String(spec.gender);
        }
        if (spec.colorBase != null) {
            avt.objData.intColorBase = int(spec.colorBase);
            avt.dataLeaf.intColorBase = int(spec.colorBase);
        }
        if (spec.colorTrim != null) {
            avt.objData.intColorTrim = int(spec.colorTrim);
            avt.dataLeaf.intColorTrim = int(spec.colorTrim);
        }
        if (spec.colorAcc != null) {
            avt.objData.intColorAccessory = int(spec.colorAcc);
            avt.dataLeaf.intColorAccessory = int(spec.colorAcc);
        }
        if (spec.colorEye != null) {
            avt.objData.intColorEye = int(spec.colorEye);
            avt.dataLeaf.intColorEye = int(spec.colorEye);
        }
        if (spec.colorSkin != null) {
            avt.objData.intColorSkin = int(spec.colorSkin);
            avt.dataLeaf.intColorSkin = int(spec.colorSkin);
        }
        if (spec.colorHair != null) {
            avt.objData.intColorHair = int(spec.colorHair);
            avt.dataLeaf.intColorHair = int(spec.colorHair);
        }

        var hasHelm:Boolean = Boolean(spec.helmFile && spec.helmLink);
        avt.dataLeaf.showHelm = hasHelm;
        avt.objData.eqp = {};
        if (spec.armorFile && spec.armorLink) {
            avt.objData.eqp.co = { sFile: String(spec.armorFile), sLink: String(spec.armorLink) };
        }
        if (hasHelm) {
            avt.objData.eqp.he = {
                sFile: String(spec.helmFile),
                sLink: String(spec.helmLink)
            };
        }
        if (spec.capeFile && spec.capeLink) {
            avt.objData.eqp.ba = { sFile: String(spec.capeFile), sLink: String(spec.capeLink) };
        }
        if (spec.weaponFile && spec.weaponLink) {
            avt.objData.eqp.Weapon = {
                sFile: String(spec.weaponFile),
                sLink: String(spec.weaponLink),
                sType: spec.weaponType ? String(spec.weaponType) : ""
            };
        }
        if (spec.runeFile && spec.runeLink) {
            avt.objData.eqp.mi = { sFile: String(spec.runeFile), sLink: String(spec.runeLink) };
        }

        previewMC.strGender = avt.objData.strGender;
        previewMC.pAV = avt;
        previewMC.pAV.pMC = previewMC;
        previewMC.world = game.world;
        previewMC.hideHPBar();
        if (previewMC.shadow != null) {
            previewMC.shadow.visible = false;
        }

        if (spec.armorFile && spec.armorLink) {
            previewMC.loadArmor(String(spec.armorFile), String(spec.armorLink));
        }
        if (hasHelm) {
            previewMC.loadHelm(String(spec.helmFile), String(spec.helmLink));
            try { previewMC.setHelmVisibility(true); } catch (helmErr:Error) {}
        } else {
            try { previewMC.setHelmVisibility(false); } catch (noHelmErr:Error) {}
            try { previewMC.loadHair(); } catch (hairErr:Error) {}
        }
        if (spec.capeFile && spec.capeLink) {
            previewMC.loadCape(String(spec.capeFile), String(spec.capeLink));
        }
        if (spec.weaponFile && spec.weaponLink) {
            previewMC.loadWeapon(String(spec.weaponFile), String(spec.weaponLink));
            if (spec.weaponType && String(spec.weaponType).toLowerCase() == "dagger") {
                try { previewMC.loadWeaponOff(String(spec.weaponFile), String(spec.weaponLink)); } catch (offErr:Error) {}
            }
        }
        if (spec.runeFile && spec.runeLink) {
            previewMC.loadMisc(String(spec.runeFile), String(spec.runeLink));
        }

        return { previewMC: previewMC, hasHelm: hasHelm };
    }

    private static function applyHelmVisibility(previewMC:*, hasHelm:Boolean):void {
        if (!hasHelm) {
            return;
        }
        try { previewMC.setHelmVisibility(true); } catch (helmVisErr:Error) {}
        try {
            if (previewMC.mcChar != null && previewMC.mcChar.head != null) {
                if (previewMC.mcChar.head.helm != null) {
                    previewMC.mcChar.head.helm.visible = true;
                }
                if (previewMC.mcChar.head.hair != null) {
                    previewMC.mcChar.head.hair.visible = false;
                }
            }
        } catch (headErr:Error) {}
    }

    public static function requestSetPreview(requestId:String, specJson:String):void {
        try {
            var game:* = Main.instance.getGame();
            if (game == null || game.world == null || game.world.myAvatar == null) {
                reply(requestId, "");
                return;
            }

            var spec:Object = JSON.parse(specJson);
            var ctx:Object = createSetPreviewMC(game, spec);
            if (ctx == null) {
                reply(requestId, "");
                return;
            }
            var previewMC:* = ctx.previewMC;
            var hasHelm:Boolean = ctx.hasHelm;
            try {
                previewMC.x = -10000;
                previewMC.y = -10000;
                Main.instance.addChild(previewMC);
            } catch (attachErr:Error) {
            }

            var settleFrames:int = 4;
            var maxWaitFrames:int = 90;
            var onSetFrame:Function = null;
            onSetFrame = function(ev:Event):void {
                maxWaitFrames--;
                if (!previewMC.artLoaded() && maxWaitFrames > 0) {
                    return;
                }
                if (--settleFrames > 0 && maxWaitFrames > 0) {
                    return;
                }
                previewMC.removeEventListener(Event.ENTER_FRAME, onSetFrame);
                applyHelmVisibility(previewMC, hasHelm);
                try { previewMC.updateColor(); } catch (colorErr:Error) {}
                try {
                    reply(requestId, renderDisplayToBase64(previewMC.mcChar as DisplayObject));
                } catch (drawErr:Error) {
                    reply(requestId, "");
                }
                try {
                    if (previewMC.parent != null) {
                        previewMC.parent.removeChild(previewMC);
                    }
                } catch (detachErr:Error) {
                }
            };
            previewMC.addEventListener(Event.ENTER_FRAME, onSetFrame);
        } catch (err:Error) {
            reply(requestId, "");
        }
    }

    public static function requestSetAnimationPreview(requestId:String, specJson:String, frameCount:int = 12, frameStep:int = 2):void {
        try {
            var game:* = Main.instance.getGame();
            if (game == null || game.world == null || game.world.myAvatar == null) {
                replyFrame(requestId, 0, 1, "");
                return;
            }

            if (frameCount < 2) frameCount = 2;
            if (frameCount > 24) frameCount = 24;
            if (frameStep < 1) frameStep = 1;
            if (frameStep > 6) frameStep = 6;

            var spec:Object = JSON.parse(specJson);
            var ctx:Object = createSetPreviewMC(game, spec);
            if (ctx == null) {
                replyFrame(requestId, 0, 1, "");
                return;
            }
            var previewMC:* = ctx.previewMC;
            var hasHelm:Boolean = ctx.hasHelm;
            try {
                previewMC.x = -10000;
                previewMC.y = -10000;
                Main.instance.addChild(previewMC);
            } catch (attachErr:Error) {
            }

            var settleFrames:int = 4;
            var maxWaitFrames:int = 90;
            var captured:int = 0;
            var tick:int = 0;
            var readyToCapture:Boolean = false;
            var fixedBounds:Rectangle = null;

            var onAnimFrame:Function = null;
            onAnimFrame = function(ev:Event):void {
                if (!readyToCapture) {
                    maxWaitFrames--;
                    if (!previewMC.artLoaded() && maxWaitFrames > 0) {
                        return;
                    }
                    if (--settleFrames > 0 && maxWaitFrames > 0) {
                        return;
                    }
                    readyToCapture = true;
                    applyHelmVisibility(previewMC, hasHelm);
                    try { previewMC.updateColor(); } catch (colorErr1:Error) {}
                    var mc:DisplayObject = previewMC.mcChar as DisplayObject;
                    if (mc != null) {
                        fixedBounds = mc.getBounds(mc);
                        if (fixedBounds != null && fixedBounds.width > 0 && fixedBounds.height > 0) {
                            fixedBounds.inflate(fixedBounds.width * 0.05, fixedBounds.height * 0.05);
                        }
                    }
                }

                if (tick++ % frameStep != 0) {
                    return;
                }

                applyHelmVisibility(previewMC, hasHelm);
                try { previewMC.updateColor(); } catch (colorErr2:Error) {}
                try {
                    var b64:String = renderDisplayToBase64(previewMC.mcChar as DisplayObject, PREVIEW_SIZE, fixedBounds);
                    replyFrame(requestId, captured, frameCount, b64);
                } catch (drawErr:Error) {
                    replyFrame(requestId, captured, frameCount, "");
                }

                captured++;
                if (captured >= frameCount) {
                    previewMC.removeEventListener(Event.ENTER_FRAME, onAnimFrame);
                    try {
                        if (previewMC.parent != null) {
                            previewMC.parent.removeChild(previewMC);
                        }
                    } catch (detachErr:Error) {
                    }
                }
            };
            previewMC.addEventListener(Event.ENTER_FRAME, onAnimFrame);
        } catch (err:Error) {
            replyFrame(requestId, 0, 1, "");
        }
    }

    private static function cacheDomain(url:String, domain:ApplicationDomain):void {
        if (_domainCache[url] == null) {
            _domainOrder.push(url);
            if (_domainOrder.length > MAX_DOMAIN_CACHE) {
                var oldest:String = String(_domainOrder.shift());
                delete _domainCache[oldest];
            }
        }
        _domainCache[url] = domain;
    }

    private static function createIconDisplay(game:*, file:String, icon:String, typeLower:String):DisplayObject {
        try {
            var cls:Class = null;
            if (typeLower == "enhancement") {
                cls = game.world.getClass("iidesign") as Class;
            } else {
                if (file != "") {
                    cls = game.world.getClass(file) as Class;
                }
                if (cls == null && icon != "") {
                    cls = game.world.getClass(icon) as Class;
                }
                if (cls == null) {
                    cls = game.world.getClass("iibag") as Class;
                }
            }
            return cls != null ? new cls() as DisplayObject : null;
        } catch (err:Error) {
        }
        return null;
    }

    private static function renderFromDomain(
        requestId:String,
        game:*,
        domain:ApplicationDomain,
        link:String,
        mode:String
    ):void {
        try {
            if (mode == "armor") {
                var gameDomain:ApplicationDomain = ApplicationDomain.currentDomain;
                try {
                    if (game.loaderInfo != null && game.loaderInfo.applicationDomain != null) {
                        gameDomain = game.loaderInfo.applicationDomain;
                    }
                } catch (domErr:Error) {
                }

                var avtMcClass:Class = gameDomain.hasDefinition("AvatarMC") ? gameDomain.getDefinition("AvatarMC") as Class : null;
                var avtClass:Class = gameDomain.hasDefinition("Avatar") ? gameDomain.getDefinition("Avatar") as Class : null;
                if (avtMcClass == null || avtClass == null) {
                    reply(requestId, "");
                    return;
                }
                var previewMC:* = new avtMcClass();
                var avt:* = new avtClass(game);
                avt.isCharPage = true;
                avt.objData = game.copyObj(game.world.myAvatar.objData);
                previewMC.strGender = avt.objData.strGender;
                previewMC.pAV = avt;
                previewMC.pAV.pMC = previewMC;
                previewMC.world = game.world;
                previewMC.hideHPBar();
                if (previewMC.shadow != null) {
                    previewMC.shadow.visible = false;
                }
                previewMC.loadArmorPiecesFromDomain(link, domain);

                // Give AvatarMC 2 frames to settle armor pieces before snapshotting.
                var framesLeft:int = 2;
                var onArmorFrame:Function = null;
                onArmorFrame = function(ev:Event):void {
                    if (--framesLeft > 0) {
                        return;
                    }
                    previewMC.removeEventListener(Event.ENTER_FRAME, onArmorFrame);
                    try {
                        reply(requestId, renderDisplayToBase64(previewMC.mcChar as DisplayObject));
                    } catch (drawErr:Error) {
                        reply(requestId, "");
                    }
                };
                previewMC.addEventListener(Event.ENTER_FRAME, onArmorFrame);
                return;
            }

            if (link == "" || !domain.hasDefinition(link)) {
                reply(requestId, "");
                return;
            }
            var itemClass:Class = domain.getDefinition(link) as Class;
            if (itemClass == null) {
                reply(requestId, "");
                return;
            }
            var disp:DisplayObject = new itemClass() as DisplayObject;
            reply(requestId, disp != null ? renderDisplayToBase64(disp) : "");
        } catch (err:Error) {
            reply(requestId, "");
        }
    }

    private static function renderDisplayToBase64(disp:DisplayObject, size:int = PREVIEW_SIZE, customBounds:Rectangle = null):String {
        if (disp == null) {
            return "";
        }
        var bounds:Rectangle = customBounds != null ? customBounds : disp.getBounds(disp);
        if (bounds.width <= 0 || bounds.height <= 0) {
            return "";
        }

        var pad:Number = 16;
        var avail:Number = size - pad * 2;
        var scale:Number = Math.min(avail / bounds.width, avail / bounds.height);
        if (scale > 12.0) {
            scale = 12.0;
        }
        if (scale <= 0) {
            return "";
        }

        var m:Matrix = new Matrix();
        m.translate(-bounds.x - bounds.width * 0.5, -bounds.y - bounds.height * 0.5);
        m.scale(scale, scale);
        m.translate(size * 0.5, size * 0.5);

        var bmp:BitmapData = new BitmapData(size, size, true, 0x00000000);
        var result:String = "";
        try {
            bmp.draw(disp, m, null, null, null, true);
            var pixels:ByteArray = bmp.getPixels(new Rectangle(0, 0, size, size));
            var out:ByteArray = new ByteArray();
            out.writeShort(size);
            out.writeShort(size);
            out.writeBytes(pixels);
            result = encodeBase64(out);
        } finally {
            bmp.dispose();
        }
        return result;
    }

    private static function encodeBase64(bytes:ByteArray):String {
        bytes.position = 0;
        var len:int = bytes.length;
        var parts:Array = [];
        var i:int = 0;
        while (i < len) {
            var b0:int = bytes[i++];
            var hasB1:Boolean = i < len;
            var b1:int = hasB1 ? bytes[i++] : 0;
            var hasB2:Boolean = i < len;
            var b2:int = hasB2 ? bytes[i++] : 0;
            var triple:int = (b0 << 16) | (b1 << 8) | b2;

            parts.push(B64_CHARS.charAt((triple >> 18) & 0x3F));
            parts.push(B64_CHARS.charAt((triple >> 12) & 0x3F));
            parts.push(hasB1 ? B64_CHARS.charAt((triple >> 6) & 0x3F) : "=");
            parts.push(hasB2 ? B64_CHARS.charAt(triple & 0x3F) : "=");
        }
        return parts.join("");
    }

    private static function reply(requestId:String, b64:String):void {
        try {
            Main.instance.external.call("itemPreviewReady", requestId, b64);
        } catch (err:Error) {
        }
    }

    private static function replyFrame(requestId:String, index:int, total:int, b64:String):void {
        try {
            Main.instance.external.call("itemPreviewFrame", requestId, index, total, b64);
        } catch (err:Error) {
        }
    }
}
}
