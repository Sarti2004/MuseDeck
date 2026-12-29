import QtQuick
import MuseScore 3.0
import "BridgeState.js" as BridgeState

MuseScore {
    id: root

    title: "MuseDeck Bridge"
    description: "Connects this MuseScore to MuseDeck (Macro Deck)."
    version: "0.8.0"
    requiresScore: false

    readonly property int port: 8094
    readonly property string instance: Date.now().toString(36) + Math.random().toString(36).slice(2)
    property bool started: false
    property int socketId: -1
    property double lastAttempt: 0
    property double lastSeen: 0
    property double activatedAt: 0
    property double lastTick: 0

    property var deferredActions: []

    // MuseScore's own palettes.
    property var paletteAccess: null
    property var paletteModel: null
    property var paletteController: null

    function isActive() {
        return Qt.application.state === Qt.ApplicationActive
    }

    function send(message) {
        if (root.socketId >= 0) {
            api.websocket.send(root.socketId, JSON.stringify(message))
        }
    }

    function sendFocus(type) {
        send({ type: type, instance: root.instance, version: root.version, active: isActive(), activatedAt: root.activatedAt })
    }

    function scoreState() {
        var score = curScore
        if (!score) {
            return null
        }

        return {
            name: score.scoreName,
            title: score.title,
            composer: score.composer,
            duration: score.duration,
            pages: score.npages,
            measures: score.nmeasures
        }
    }

    // Not a public API: MuseScore's internal palette module, legacy plugins may import. It only because 4.7 has a single global context(might crush in future).
    function loadPalettes() {
        if (root.paletteModel) {
            return
        }
        if (mscoreMajorVersion !== 4 || mscoreMinorVersion !== 7) {
            throw new Error("Palettes need MuseScore 4.7")
        }
        if (!root.paletteAccess) {
            root.paletteAccess = Qt.createQmlObject("import MuseScore.Palette\nPaletteRootModel {}", root, "PaletteAccess")
        }

        var provider = root.paletteAccess.paletteProvider
        if (!provider) {
            throw new Error("No palette provider")
        }


        var model = provider.mainPaletteModel
        if (String(model).indexOf("PaletteCellFilterProxyModel") >= 0) {
            throw new Error("The palettes are being searched")
        }
        root.paletteController = provider.mainPaletteController
        root.paletteModel = model
    }

    function paletteText(index) {
        return String(root.paletteModel.data(index, Qt.ToolTipRole) || "")
    }

    // item's icon
    function paletteItemKey(index) {
        var data = root.paletteModel.data(index, Qt.UserRole + 4) // PaletteTreeModel::MimeDataRole
        var cell = data ? data["application/musescore/palette/cell"] : null
        return cell ? BridgeState.paletteItemKey(new Uint8Array(cell), Qt.md5) : ""
    }

    function palettes() {
        loadPalettes()
        var model = root.paletteModel
        var result = []
        for (var row = 0; row < model.rowCount(); row++) {
            var palette = model.index(row, 0)
            var items = []
            var keys = []
            for (var i = 0; i < model.rowCount(palette); i++) {
                var item = model.index(i, 0, palette)
                items.push(paletteText(item))
                keys.push(paletteItemKey(item))
            }
            result.push({ name: paletteText(palette), items: items, keys: keys })
        }
        return result
    }

    function applyPaletteItem(request) {
        loadPalettes()
        var palette = root.paletteModel.index(request.palette, 0)
        var item = root.paletteModel.index(request.item, 0, palette)
        if (!palette.valid || !item.valid || paletteText(palette) !== request.paletteName || paletteText(item) !== request.itemName) {
            throw new Error("palettes-changed")
        }
        if (!root.paletteController.applyPaletteElement(item, Qt.NoModifier)) {
            throw new Error("nothing-selected")
        }
    }

    function checkExpiry(request) {        
        if (request.expiresAt && Date.now() > request.expiresAt) {
            throw new Error("Expired")
        }
    }

    function handle(message) {
        var request
        try {
            request = JSON.parse(message)
        } catch (e) {
            return
        }

        try {
            switch (request.type) {
            case "ping":
                send({ id: request.id, ok: true, version: root.version })
                return
            case "state":
                send({ id: request.id, ok: true, version: root.version, score: scoreState() })
                return
            case "cmd":
                if (!request.action) {
                    throw new Error("Missing action")
                }
                checkExpiry(request)
                if (request.deferred) {
                    root.deferredActions.push(request.action)
                    deferredRunner.restart()
                    break
                }
                cmd(request.action)
                break
            case "palettes":
                send({ id: request.id, ok: true, version: root.version, palettes: palettes() })
                return
            case "palette-apply":
                checkExpiry(request)
                applyPaletteItem(request)
                break
            default:
                throw new Error("Unknown request type: " + request.type)
            }
            send({ id: request.id, ok: true })
        } catch (e) {
            send({ id: request.id, ok: false, error: e.message || String(e) })
        }
    }

    function connect() {
        if (root.socketId >= 0) {
            var old = root.socketId
            root.socketId = -1
            api.websocket.close(old)
        }

        root.lastAttempt = Date.now()
        api.websocket.open(root.port, function (id) {
            root.socketId = id
            root.lastSeen = Date.now()
            api.websocket.onMessage(id, function (message) {
                root.lastSeen = Date.now()
                root.handle(message)
            })
            root.sendFocus("hello")
        })
    }

    // A plugin's dialog blocks cmd() until it's closed. Running it from the socket's handler would block the socket too.
    Timer {
        id: deferredRunner
        interval: 1
        onTriggered: {
            var action = root.deferredActions.shift()
            if (root.deferredActions.length > 0) {
                restart()
            }
            if (action) {
                cmd(action)
            }
        }
    }

    // MuseDeck pings every few seconds.
    Timer {
        interval: 2000
        running: root.started
        repeat: true
        onTriggered: {
            var now = Date.now()
            var late = now - root.lastTick > 4000
            root.lastTick = now
            if (late) {
                return
            }
            if (root.socketId >= 0 ? now - root.lastSeen > 8000 : now - root.lastAttempt > 4000) {
                root.connect()
            }
        }
    }

    Connections {
        target: Qt.application
        enabled: root.started

        function onStateChanged() {
            if (root.isActive()) {
                root.activatedAt = Date.now()
            }
            root.sendFocus("focus")
        }
    }

    Timer {
        id: palettesChanged
        interval: 500
        onTriggered: root.send({ type: "palettes-changed" })
    }

    Connections {
        target: root.paletteAccess ? root.paletteAccess.paletteProvider : null

        function onUserPaletteChanged() {
            palettesChanged.restart()
        }

        function onMainPaletteChanged() {
            if (!root.paletteModel) {
                palettesChanged.restart()
            }
        }
    }

    Connections {
        target: root.paletteModel

        function onModelReset() {
            palettesChanged.restart()
        }
    }

    function scoreOpened() {
        root.activatedAt = Date.now()
        if (root.started) {
            root.sendFocus("focus")
            return
        }

        root.started = true
        root.connect()
    }

    onRun: {
        if (!BridgeState.running) {
            BridgeState.running = root
        }
        BridgeState.running.scoreOpened()
    }
}
