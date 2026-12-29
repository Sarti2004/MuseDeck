.pragma library

// Shared by every run of the bridge in one MuseScore window, so that only the first one connects.
var running = null

// Keep in step with item_key() in tools/palette-icons/build_icon_pack.py.
function paletteItemKey(bytes, md5) {
    var xml = ""
    for (var i = 0; i < bytes.length; i++) {
        xml += String.fromCharCode(bytes[i])
    }

    var cell = /<Cell([^>]*)>([\s\S]*)/.exec(xml)
    if (!cell) {
        return ""
    }
    var name = / name="([^"]*)"/.exec(cell[1])
    var body = cell[2].replace(/<(mag|xoffset|yoffset|tag|staff)>[^<]*<\/\1>/g, "")
    var text = ((name ? name[1] : "") + "\n" + body).replace(/[ \t\r\n]+/g, " ")
    // escape() leaves only ASCII, so the encoding md5() uses doesn't matter.
    return md5(escape(text)).slice(0, 16)
}
