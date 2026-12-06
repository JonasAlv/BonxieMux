package skua.module {
public class DisableCollisions extends Module {
    private var _old:*;
    private var _oldR:*;
    private var _savedWorld:*;

    public function DisableCollisions() {
        super("DisableCollisions");
    }

    override public function onToggle(game:*):void {
        if (!game || !game.world) {
            return;
        }
        var world:* = game.world;
        if (enabled) {
            if (_savedWorld !== world) {
                _old = null;
                _oldR = null;
                _savedWorld = world;
            }
            if (world.arrSolid && world.arrSolid.length > 0) {
                _old = world.arrSolid;
            }
            if (world.arrSolidR && world.arrSolidR.length > 0) {
                _oldR = world.arrSolidR;
            }
            world.arrSolid = [];
            world.arrSolidR = [];
        } else {
            if (_savedWorld === world) {
                if (_old != null) {
                    world.arrSolid = _old;
                }
                if (_oldR != null) {
                    world.arrSolidR = _oldR;
                }
            }
            _old = null;
            _oldR = null;
            _savedWorld = null;
        }
    }

    override public function onFrame(game:*):void {
        onToggle(game);
    }
}

}