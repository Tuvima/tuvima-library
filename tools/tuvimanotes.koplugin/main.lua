local WidgetContainer = require("ui/widget/container/widgetcontainer")
local UIManager = require("ui/uimanager")
local InfoMessage = require("ui/widget/infomessage")
local NetworkMgr = require("ui/network/manager")
local json = require("json")
local socketutil = require("socketutil")
local ltn12 = require("ltn12")
local http = require("socket.http")
local prepare = require("tuvimaexchange")
local Notes = WidgetContainer:extend{ name="tuvimanotes", is_doc_only=true }

-- KOReader JSON builds differ in how they encode an empty Lua table.
local function envelope(book)
    local fields = {}
    for name, value in pairs(book) do
        local array = type(value) == "table" and #value == 0
        fields[#fields+1] = json.encode(name) .. ":" .. (array and "[]" or json.encode(value))
    end
    return '{"books":[{' .. table.concat(fields, ",") .. '}]}'
end

local function request(settings, route, book)
    local root = settings.custom_server:gsub("/+$", ""):match("^(https://[^/?#@]+[^?#@]*)/reader%-catalog/kosync$")
    assert(root and settings.username == "tuvima" and settings.userkey)
    local body = book and envelope(book)
    assert(not body or #body <= 1048576)
    local headers = { ["x-auth-user"]=settings.username, ["x-auth-key"]=settings.userkey,
        ["accept"]="application/json" }
    if body then
        headers["content-type"] = "application/json"
        headers["content-length"] = tostring(#body)
    end
    local response, size = {}, 0
    socketutil:set_timeout(5, 20)
    local ok, sent, status = pcall(http.request, {
        method=body and "POST" or "GET", redirect=false, headers=headers,
        url=root .. "/reader-catalog/readest/api/v1/koreader/plugin/" .. route,
        source=body and ltn12.source.string(body),
        sink=function(chunk)
            if chunk then
                size = size + #chunk
                if size > 4194304 then return nil, "Response too large" end
                response[#response+1] = chunk
            end
            return 1
        end,
    })
    socketutil:reset_timeout()
    assert(ok and sent and tonumber(status) == 200)
    return assert(json.decode(table.concat(response)))
end

function Notes:sync()
    local ui = self.ui
    local settings = ui.kosync.settings
    local document = ui.doc_settings:readSetting("partial_md5_checksum")
    assert(ui.rolling and ui.document.file:lower():match("%.epub$") and document and #document == 32)
    local capabilities = {}
    for _, name in ipairs(request(settings, "version").capabilities) do capabilities[name] = true end
    assert(capabilities["tuvima-notes"])
    local scope = require("ffi/sha2").sha256(settings.custom_server .. settings.userkey .. document)
    local state = ui.doc_settings:readSetting("tuvima_notes", {})
    local book, apply = prepare(ui, document, state.scope == scope and state.saved or {},
        capabilities["explicit-removals"])
    local result = request(settings, "annotations/exchange", book).results[1]
    local saved, ack, skipped, more = apply(result)
    ui.doc_settings:saveSetting("tuvima_notes", { scope=scope, saved=saved })
    ui:saveSettings()
    UIManager:setDirty(ui.dialog, "partial")
    if #ack.applied + #ack.deleted > 0 then
        assert(request(settings, "annotations/exchange-ack", ack).accepted)
    end
    local summary = string.format("Library notes: %d sent, %d applied, %d removed here, %d skipped.",
        #book.changes, #ack.applied, #ack.deleted, skipped)
    return summary .. (more and " Sync again for more." or " Check Notebook for conflicts.")
end

function Notes:init()
    self.ui.menu:registerToMainMenu(self)
end

function Notes:addToMainMenu(items)
    items.tuvimanotes = {
        text="Sync Library notes",
        enabled_func=function() return self.ui.rolling and self.ui.kosync ~= nil end,
        callback=function()
            NetworkMgr:runWhenOnline(function()
                local ok, message = pcall(self.sync, self)
                UIManager:show(InfoMessage:new{ text=ok and message or
                    "Sync incomplete. Check Progress sync sign-in, the selected EPUB and Library notes permission, then retry." })
            end)
        end,
    }
end

return Notes
