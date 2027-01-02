-- Run with Lua from the checkout root. Test fingerprints are transparent stand-ins.
package.path = "tools/tuvimanotes.koplugin/?.lua;" .. package.path
package.preload["ffi/sha2"] = function()
    local function identity(value) return value end
    return { md5=identity, sha256=identity }
end
package.preload["ui/event"] = function() return { new=function() return {} end } end
local prepare = require("tuvimaexchange")
local items = {}
local ui = {
    handleEvent=function() end,
    annotation={
        annotations=items,
        updateItemByXPointer=function() end,
        addItem=function(_, item) table.insert(items, item) return #items end,
        isTextAtXPointers=function(_, text) return text == "Morning" end,
    },
    bookmark={ removeItem=function(_, item, index) assert(table.remove(items, index) == item) end },
}
local function mark(id)
    return { key="date|" .. id, datetime="date", posFormat="xpointer", pos0=id, pos1=id .. "end",
        text="Morning", drawer="lighten", color="green", note="Private", serverId=5, version=1 }
end
local function response(add, edit, delete)
    return { hash="book", toApply={ add=add or {}, edit=edit or {}, delete=delete or {} } }
end
local function run()
    local localNote = mark("one")
    items[1] = localNote
    local request, apply = prepare(ui, "book", {}, true)
    assert(#request.changes == 1 and request.changes[1].note == "Private")
    local other = mark("two")
    local wrong = mark("three")
    wrong.text = "Evening"
    local saved, ack, skipped = apply(response({ other, wrong }))
    assert(#ack.applied == 1 and skipped == 1 and #items == 2)
    request, apply = prepare(ui, "book", saved, true)
    assert(#request.changes == 0 and #request.keys == 2)
    other.note = "Library edit"
    saved, ack = apply(response(nil, { other }))
    assert(items[2].note == "Library edit" and #ack.applied == 1)
    items[2].note = "Device edit"
    request, apply = prepare(ui, "book", saved, true)
    assert(#request.changes == 1 and request.changes[1].note == "Device edit")
    saved, ack = apply(response(nil, nil, { other }))
    assert(#ack.deleted == 0 and #items == 2)
    table.remove(items, 1)
    request, apply = prepare(ui, "book", saved, false)
    assert(#request.removedKeys == 0)
    request, apply = prepare(ui, "book", saved, true)
    assert(request.removedKeys[1] == localNote.key)
    saved, ack = apply(response(nil, nil, { other }))
    assert(#ack.deleted == 1 and #items == 0)
    for n=1,51 do items[n] = mark(tostring(n)) end
    request, apply = prepare(ui, "book", saved, true)
    assert(#request.changes == 50 and not request.keysComplete)
    local more
    saved, ack, skipped, more = apply(response(nil, { items[51] }))
    assert(more and skipped == 1 and #ack.applied == 0)
    request = prepare(ui, "book", saved, true)
    assert(#request.changes == 1 and request.keysComplete)
    items[2] = items[1]
    assert(not pcall(prepare, ui, "book", saved, true))
    assert(loadfile("tools/tuvimanotes.koplugin/main.lua"))
    assert(loadfile("tools/tuvimanotes.koplugin/_meta.lua"))
end
run()
-- Exercise the plugin entry point without a network, device or real credentials.
local persisted, allowed, calls = false, false, 0
local function mock(name, value)
    package.preload[name] = function() return value end
end
mock("ui/widget/container/widgetcontainer", { extend=function(_, options) return options end })
mock("ui/uimanager", { setDirty=function() end })
mock("ui/widget/infomessage", {})
mock("ui/network/manager", {})
mock("socketutil", { set_timeout=function() end, reset_timeout=function() end })
mock("ltn12", { source={ string=function(body) return body end } })
mock("json", {
    encode=function(v) return type(v) == "string" and '"' .. v .. '"' or "true" end,
    decode=function(route)
        if route == "version" then return { capabilities=allowed and {"tuvima-notes"} or {} } end
        if route == "exchange" then
            local result = response({ mark("remote") })
            result.hash = string.rep("a", 32)
            return { results={ result } }
        end
        return { accepted=true }
    end,
})
mock("socket.http", { request=function(req)
    calls = calls + 1
    assert(req.headers["x-auth-key"] == "test" and req.redirect == false)
    local route = req.url:match("([^/]+)$")
    if route == "exchange" then
        assert(req.method == "POST" and req.source:find('"keys":[]', 1, true))
    elseif route == "exchange-ack" then
        assert(persisted)
    end
    req.sink(route)
    return 1, 200
end })
local plugin = require("main")
plugin.ui = ui
ui.rolling = true
ui.document = { file="private.epub" }
ui.kosync = { settings={ username="tuvima", userkey="test",
    custom_server="https://library.test/reader-catalog/kosync" } }
ui.doc_settings = {
    readSetting=function(_, field, default)
        if field == "partial_md5_checksum" then return string.rep("a", 32) end
        return default
    end,
    saveSetting=function(_, field, data) assert(field == "tuvima_notes" and data.saved) end,
}
ui.saveSettings = function() persisted = true end
for i=#items,1,-1 do items[i] = nil end
assert(not pcall(plugin.sync, plugin) and calls == 1)
allowed = true
plugin:sync()
assert(calls == 4 and #items == 1 and persisted)
print("KOReader annotation exchange passed")
