-- TatchiPenRinguBridge: Reliable bridge plugin for TatchiPen Ringu Stylus Action Ring on Windows 11
-- Communicates via atomic command/state files in %LOCALAPPDATA%\TatchiPenRingu\bridge\
-- Triggered via layout-independent GTK accelerators (works in English, Hebrew, or any keyboard layout).

local BRIDGE_DIR = nil
local CMD_FILE = nil
local ACK_FILE = nil
local ACK_TMP = nil

local function initPaths()
  if BRIDGE_DIR ~= nil then return end
  local localAppData = os.getenv("LOCALAPPDATA") or os.getenv("TEMP") or "."
  BRIDGE_DIR = localAppData .. "\\TatchiPenRingu\\bridge"
  CMD_FILE = BRIDGE_DIR .. "\\cmd.txt"
  ACK_FILE = BRIDGE_DIR .. "\\ack.json"
  ACK_TMP = BRIDGE_DIR .. "\\ack.json.tmp"
end

function initUi()
  initPaths()
  app.registerUi({
    menu = "TatchiPen Ringu: Execute Ring Action",
    callback = "executeCommand",
    accelerator = "<Control><Alt><Shift>F9"
  })
  app.registerUi({
    menu = "TatchiPen Ringu: Sync Active State",
    callback = "syncState",
    accelerator = "<Control><Alt><Shift>F10"
  })
  -- Never query ActionDatabase/ToolInfo during initUi() (Control::Control hasn't constructed ActionDatabase yet).
  local f = io.open(ACK_TMP, "w")
  if f then
    f:write('{"nonce":"init","ok":true,"error":"","tool":"unknown","color":-1,"penColor":-1,"penSize":"","highlighterColor":-1,"eraserType":"","eraserSize":"","drawingType":"","sidebarVisible":false,"zoom":1.0,"page":1,"pageCount":1,"pageBg":""}')
    f:close()
    local ok = pcall(app.glib_rename, ACK_TMP, ACK_FILE)
    if not ok then
      os.remove(ACK_FILE)
      os.rename(ACK_TMP, ACK_FILE)
    end
  end
end

local function jsonEscape(s)
  if s == nil then return "" end
  s = tostring(s)
  s = s:gsub("\\", "\\\\")
  s = s:gsub('"', '\\"')
  s = s:gsub("\r", "")
  s = s:gsub("\n", "\\n")
  return s
end

local function readActiveState()
  local state = {
    tool = "unknown",
    color = -1,
    penColor = -1,
    penSize = "",
    highlighterColor = -1,
    eraserType = "",
    eraserSize = "",
    drawingType = "",
    sidebarVisible = false,
    zoom = 1.0,
    page = 1,
    pageCount = 1,
    pageBg = ""
  }

  local okActive, active = pcall(app.getToolInfo, "active")
  if okActive and type(active) == "table" then
    if active["type"] then state.tool = tostring(active["type"]) end
    if type(active["color"]) == "number" then state.color = math.floor(active["color"]) end
    if active["drawingType"] then state.drawingType = tostring(active["drawingType"]) end
  end

  local okPen, pen = pcall(app.getToolInfo, "pen")
  if okPen and type(pen) == "table" then
    if type(pen["color"]) == "number" then state.penColor = math.floor(pen["color"]) end
    if type(pen["size"]) == "table" and pen["size"]["name"] then
      state.penSize = tostring(pen["size"]["name"])
    elseif type(pen["size"]) == "string" then
      state.penSize = pen["size"]
    end
  end

  local okHl, hl = pcall(app.getToolInfo, "highlighter")
  if okHl and type(hl) == "table" then
    if type(hl["color"]) == "number" then state.highlighterColor = math.floor(hl["color"]) end
  end

  local okEr, er = pcall(app.getToolInfo, "eraser")
  if okEr and type(er) == "table" then
    if er["type"] then state.eraserType = tostring(er["type"]) end
    if type(er["size"]) == "table" and er["size"]["name"] then
      state.eraserSize = tostring(er["size"]["name"])
    elseif type(er["size"]) == "string" then
      state.eraserSize = er["size"]
    end
  end

  local okSb, sb = pcall(app.getActionState, "show-sidebar")
  if okSb and type(sb) == "boolean" then
    state.sidebarVisible = sb
  end

  local okZ, z = pcall(app.getZoom)
  if okZ and type(z) == "number" then
    state.zoom = z
  end

  local okDoc, doc = pcall(app.getDocumentStructure)
  if okDoc and type(doc) == "table" then
    if type(doc["currentPage"]) == "number" then state.page = math.floor(doc["currentPage"]) end
    if type(doc["pages"]) == "table" then
      state.pageCount = #doc["pages"]
      local curPage = doc["pages"][state.page]
      if type(curPage) == "table" and curPage["pageTypeFormat"] then
        state.pageBg = tostring(curPage["pageTypeFormat"])
      end
    end
  end

  return state
end

function writeStateAck(nonce, ok, errMsg)
  initPaths()
  local st = readActiveState()
  local payload = string.format(
    '{"nonce":"%s","ok":%s,"error":"%s","tool":"%s","color":%d,"penColor":%d,"penSize":"%s","highlighterColor":%d,"eraserType":"%s","eraserSize":"%s","drawingType":"%s","sidebarVisible":%s,"zoom":%.4f,"page":%d,"pageCount":%d,"pageBg":"%s"}',
    jsonEscape(nonce),
    ok and "true" or "false",
    jsonEscape(errMsg),
    jsonEscape(st.tool),
    st.color,
    st.penColor,
    jsonEscape(st.penSize),
    st.highlighterColor,
    jsonEscape(st.eraserType),
    jsonEscape(st.eraserSize),
    jsonEscape(st.drawingType),
    st.sidebarVisible and "true" or "false",
    st.zoom,
    st.page,
    st.pageCount,
    jsonEscape(st.pageBg)
  )

  local f = io.open(ACK_TMP, "w")
  if f then
    f:write(payload)
    f:close()
    local renamed = pcall(app.glib_rename, ACK_TMP, ACK_FILE)
    if not renamed then
      os.remove(ACK_FILE)
      os.rename(ACK_TMP, ACK_FILE)
    end
  end
end

local function clearDrawingTypes()
  local drawActions = {
    "tool-draw-shape-recognizer",
    "tool-draw-rectangle",
    "tool-draw-ellipse",
    "tool-draw-arrow",
    "tool-draw-double-arrow",
    "tool-draw-coordinate-system",
    "tool-draw-line",
    "tool-draw-spline"
  }
  for _, act in ipairs(drawActions) do
    local ok, cur = pcall(app.getActionState, act)
    if ok and cur == true then
      pcall(app.changeActionState, act, false)
    end
  end
end

local function mapSize(name)
  if name == "very_fine" or name == "veryThin" then return app.C.ToolSize_veryThin end
  if name == "fine" or name == "thin" then return app.C.ToolSize_thin end
  if name == "medium" then return app.C.ToolSize_medium end
  if name == "thick" then return app.C.ToolSize_thick end
  if name == "very_thick" or name == "veryThick" then return app.C.ToolSize_veryThick end
  return app.C.ToolSize_medium
end

local function applyColor(toolName, colorNum)
  pcall(app.changeToolColor, { color = colorNum, tool = toolName, selection = true })
  pcall(app.changeActionState, "tool-color", colorNum)
end

local function dispatch(cmd, arg1, arg2)
  if cmd == "pen" then
    app.changeActionState("select-tool", app.C.Tool_pen)
    clearDrawingTypes()
    return true
  elseif cmd == "pen_color" then
    local col = tonumber(arg1)
    if not col then return false, "invalid color" end
    app.changeActionState("select-tool", app.C.Tool_pen)
    applyColor("pen", col)
    return true
  elseif cmd == "pen_size" then
    app.changeActionState("select-tool", app.C.Tool_pen)
    app.changeActionState("tool-pen-size", mapSize(arg1))
    return true

  elseif cmd == "highlighter" then
    app.changeActionState("select-tool", app.C.Tool_highlighter)
    if arg1 and arg1 ~= "" then
      local col = tonumber(arg1)
      if col then applyColor("highlighter", col) end
    end
    return true
  elseif cmd == "highlighter_size" then
    app.changeActionState("select-tool", app.C.Tool_highlighter)
    app.changeActionState("tool-highlighter-size", mapSize(arg1))
    return true

  elseif cmd == "eraser" then
    app.changeActionState("select-tool", app.C.Tool_eraser)
    return true
  elseif cmd == "eraser_mode" then
    app.changeActionState("select-tool", app.C.Tool_eraser)
    if arg1 == "default" or arg1 == "standard" then
      app.changeActionState("tool-eraser-type", app.C.EraserType_default)
    elseif arg1 == "whiteout" then
      app.changeActionState("tool-eraser-type", app.C.EraserType_whiteout)
    elseif arg1 == "delete_stroke" or arg1 == "deleteStroke" then
      app.changeActionState("tool-eraser-type", app.C.EraserType_deleteStroke)
    end
    return true
  elseif cmd == "eraser_size" then
    app.changeActionState("select-tool", app.C.Tool_eraser)
    app.changeActionState("tool-eraser-size", mapSize(arg1))
    return true

  elseif cmd == "draw_line" then
    app.changeActionState("select-tool", app.C.Tool_pen)
    clearDrawingTypes()
    app.changeActionState("tool-draw-line", true)
    return true
  elseif cmd == "draw_rect" then
    app.changeActionState("select-tool", app.C.Tool_pen)
    clearDrawingTypes()
    app.changeActionState("tool-draw-rectangle", true)
    return true
  elseif cmd == "draw_ellipse" then
    app.changeActionState("select-tool", app.C.Tool_pen)
    clearDrawingTypes()
    app.changeActionState("tool-draw-ellipse", true)
    return true
  elseif cmd == "draw_arrow" then
    app.changeActionState("select-tool", app.C.Tool_pen)
    clearDrawingTypes()
    app.changeActionState("tool-draw-arrow", true)
    return true
  elseif cmd == "draw_coords" then
    app.changeActionState("select-tool", app.C.Tool_pen)
    clearDrawingTypes()
    app.changeActionState("tool-draw-coordinate-system", true)
    return true
  elseif cmd == "draw_shape_rec" then
    app.changeActionState("select-tool", app.C.Tool_pen)
    clearDrawingTypes()
    app.changeActionState("tool-draw-shape-recognizer", true)
    return true
  elseif cmd == "setsquare" then
    app.activateAction("setsquare")
    return true
  elseif cmd == "compass" then
    app.activateAction("compass")
    return true

  elseif cmd == "select_rect" then
    app.changeActionState("select-tool", app.C.Tool_selectRect)
    return true
  elseif cmd == "select_lasso" then
    app.changeActionState("select-tool", app.C.Tool_selectRegion)
    return true
  elseif cmd == "select_object" then
    app.changeActionState("select-tool", app.C.Tool_selectObject)
    return true
  elseif cmd == "vertical_space" then
    app.changeActionState("select-tool", app.C.Tool_verticalSpace)
    return true
  elseif cmd == "hand" then
    app.changeActionState("select-tool", app.C.Tool_hand)
    return true

  elseif cmd == "text" then
    app.changeActionState("select-tool", app.C.Tool_text)
    if arg1 and arg1 ~= "" then
      local col = tonumber(arg1)
      if col then applyColor("text", col) end
    end
    return true

  elseif cmd == "undo" then
    app.activateAction("undo")
    return true
  elseif cmd == "redo" then
    app.activateAction("redo")
    return true
  elseif cmd == "copy" then
    app.activateAction("copy")
    return true
  elseif cmd == "paste" then
    app.activateAction("paste")
    return true
  elseif cmd == "delete_selection" then
    app.activateAction("delete")
    return true

  elseif cmd == "page_new_after" then
    app.activateAction("new-page-after")
    return true
  elseif cmd == "page_new_before" then
    app.activateAction("new-page-before")
    return true
  elseif cmd == "page_duplicate" then
    app.activateAction("duplicate-page")
    return true
  elseif cmd == "page_move_up" then
    app.activateAction("move-page-towards-beginning")
    return true
  elseif cmd == "page_move_down" then
    app.activateAction("move-page-towards-end")
    return true
  elseif cmd == "page_delete" then
    app.activateAction("delete-page")
    return true
  elseif cmd == "toggle_sidebar" then
    local cur = app.getActionState("show-sidebar")
    app.changeActionState("show-sidebar", not cur)
    return true
  elseif cmd == "page_bg" then
    if arg1 and arg1 ~= "" then
      app.changeCurrentPageBackground(arg1)
      return true
    end
    return false, "missing bg type"

  elseif cmd == "zoom_fit" then
    app.activateAction("zoom-fit")
    return true
  elseif cmd == "zoom_100" then
    app.activateAction("zoom-100")
    return true
  elseif cmd == "zoom_in" then
    app.activateAction("zoom-in")
    return true
  elseif cmd == "zoom_out" then
    app.activateAction("zoom-out")
    return true
  elseif cmd == "sync" then
    return true
  end

  return false, "unknown command: " .. tostring(cmd)
end

function executeCommand()
  initPaths()
  local f = io.open(CMD_FILE, "r")
  if not f then
    writeStateAck("missing", false, "cmd file not found")
    return
  end
  local line = f:read("*l") or ""
  f:close()

  local parts = {}
  for token in string.gmatch(line .. "|", "(.-)|") do
    table.insert(parts, token)
  end
  local nonce = parts[1] or "0"
  local cmd = parts[2] or ""
  local arg1 = parts[3] or ""
  local arg2 = parts[4] or ""

  local okCall, resOk, errMsg = pcall(dispatch, cmd, arg1, arg2)
  if not okCall then
    writeStateAck(nonce, false, tostring(resOk))
  else
    writeStateAck(nonce, resOk == true, errMsg or "")
  end
end

function syncState()
  initPaths()
  writeStateAck("sync", true, "")
end
