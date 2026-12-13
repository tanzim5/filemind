import SwiftUI
import QuickLook
import ServiceManagement

@main struct FileMind: App {
    @NSApplicationDelegateAdaptor(Delegate.self) var delegate
    @StateObject private var library = Library()
    @AppStorage("appearance") var appearance = "System"
    @Environment(\.openWindow) var openWindow
    var body: some Scene {
        Window("File Mind", id:"main") {
            Workspace().environmentObject(library)
                .frame(minWidth:800, minHeight:540)
                .preferredColorScheme(appearance == "System" ? nil : appearance == "Dark" ? .dark : .light)
                .onAppear { if library.model == nil { library.begin() } }
        }.defaultSize(width:1160,height:760)
        Settings { Preferences().environmentObject(library) }
        MenuBarExtra("File Mind", systemImage:"photo.stack") {
            Button("Open File Mind") { openWindow(id:"main"); NSApp.activate(ignoringOtherApps:true) }
            SettingsLink { Text("Settings…") }
            Divider()
            Button("Quit File Mind") { NSApp.terminate(nil) }
        }
    }
}

struct Appearance: View {
    @AppStorage("appearance") var appearance = "System"
    var body: some View {
        Picker("Appearance", selection:$appearance) {
            ForEach(["System","Light","Dark"], id:\.self) { Text($0) }
        }.pickerStyle(.segmented)
    }
}

struct Preferences: View {
    @EnvironmentObject var lib: Library
    @AppStorage("cpu") var cpu = false
    @State var login = SMAppService.mainApp.status == .enabled
    @State var issue = ""
    var body: some View {
        Form {
            Appearance()
            Toggle("Start at login",isOn:$login).onChange(of:login) { _, enabled in
                do {
                    if enabled { try SMAppService.mainApp.register() }
                    else { try SMAppService.mainApp.unregister() }
                    issue = ""
                } catch { issue = error.localizedDescription }
            }
            if !issue.isEmpty { Text(issue) }
            Toggle("Use MLX on CPU after restart", isOn:$cpu)
            Button("Clear recent searches") { lib.recent = []; UserDefaults.standard.removeObject(forKey:"history") }
            Button("Show local data in Finder") { NSWorkspace.shared.open(lib.api.home) }
            ForEach(lib.roots) { root in
                HStack {
                    Text(root.path).truncationMode(.middle).lineLimit(1)
                    Spacer()
                    Text("\(root.indexed) indexed · \(root.errors) errors")
                    Button("Rescan") { lib.action("roots/\(root.id)/index") }
                }
            }
        }.formStyle(.grouped).frame(width:540,height:390)
    }
}

struct Workspace: View {
    @EnvironmentObject var lib: Library
    @State var newSpace = ""
    @State var creating = false
    @State var folderSort = "Largest"
    @State var folderFilter = ""
    @State private var search = ""
    var columns: [GridItem] { [GridItem(.adaptive(minimum:lib.size), spacing:12)] }
    var body: some View {
        Group {
            if let model = lib.model {
                if model.ready && !lib.roots.isEmpty { browser }
                else { welcome(model) }
            } else { ProgressView("Starting File Mind…") }
        }
        .alert("File Mind", isPresented:Binding(get:{ lib.error != nil }, set:{ if !$0 { lib.error = nil } })) {
            Button("Retry") { if lib.model == nil { lib.begin() } else { lib.reload() } }
            Button("Dismiss", role:.cancel) {}
        } message: { Text(lib.error ?? "") }
        .quickLookPreview($lib.preview)
    }

    func welcome(_ model: Model) -> some View {
        VStack(spacing:20) {
            Image(nsImage:NSApp.applicationIconImage).resizable().frame(width:88,height:88)
            Text("Welcome to File Mind").font(.largeTitle.bold())
            Text("Search photos, videos, sounds and documents by what you remember.\nYour files and search index stay on this Mac.")
                .multilineTextAlignment(.center).foregroundStyle(.secondary)
            Appearance().frame(width:350)
            if model.running {
                ProgressView(value:min(model.done,max(1,model.total)),total:max(1,model.total)) {
                    Text("Preparing MLX · \(Int(model.done / 1000000)) MB")
                }.frame(width:340)
            } else if !model.ready {
                if let message = model.error { Text(message).foregroundStyle(.red) }
                Button("Download local model · about 1.2 GB") { lib.action("model/download") }
                    .buttonStyle(.borderedProminent).controlSize(.large)
            } else {
                Button("Choose a folder…") { lib.choose() }.buttonStyle(.borderedProminent).controlSize(.large)
            }
        }.padding(36).frame(maxWidth:.infinity,maxHeight:.infinity).background(.regularMaterial)
    }

    var browser: some View {
        NavigationSplitView {
            List(selection:Binding(get:{ lib.section },set:{ page in
                search = ""
                lib.navigate(page)
            })) {
                ForEach(SectionID.allCases,id:\.self) { page in Label(page.rawValue,systemImage:page.symbol).tag(page) }
                Section("File types") {
                    type("Photos","photo","image")
                    type("Videos","film","video")
                    type("Sounds","waveform","audio")
                    type("Documents","doc","doc")
                    type("Text","text.alignleft","text")
                }
            }.listStyle(.sidebar).navigationSplitViewColumnWidth(min:180,ideal:208)
            .safeAreaInset(edge:.bottom) {
                VStack(alignment:.leading,spacing:10) {
                    if let s = lib.status, s.running {
                        ProgressView(value:Double(s.done),total:Double(max(1,s.done,s.total)))
                        HStack {
                            Text("\(s.done) of \(s.total)").font(.caption)
                            Spacer()
                            Button("Stop") { lib.action("index/stop") }
                        }
                    }
                    SettingsLink { Label("Settings",systemImage:"gearshape") }.buttonStyle(.plain)
                }.padding()
            }
        } detail: {
            ScrollView {
                VStack(alignment:.leading,spacing:16) {
                    if lib.scope != nil {
                        Button("Back to \(lib.section?.rawValue ?? "Library")") { lib.navigate(lib.section) }
                    }
                    if lib.section == .folders && lib.scope == nil { folderGrid }
                    else if lib.section == .discover && lib.scope == nil { discover }
                    else if lib.section == .duplicates { duplicates }
                    else {
                        LazyVGrid(columns:columns,spacing:14) {
                            ForEach(lib.assets) { tile($0) }
                        }
                        if lib.more { Button("Load more") { lib.reload(append:true) } }
                        if lib.assets.isEmpty && !lib.busy {
                            ContentUnavailableView(lib.status?.running == true ? "Reading your files" : "No files found",systemImage:"magnifyingglass")
                        }
                    }
                    if lib.busy { ProgressView().controlSize(.small) }
                }.padding(18)
            }.id(lib.scope?.value ?? lib.section?.rawValue ?? "")
            .navigationTitle(lib.scope?.label ?? lib.section?.rawValue ?? "Library")
            .searchable(text:$search,placement:.toolbar,prompt:"Search your files")
            .searchSuggestions { ForEach(lib.recent,id:\.self) { Text($0).searchCompletion($0) } }
            .onSubmit(of:.search) { lib.query = search; lib.search() }
            .onChange(of:search) { _, value in
                if value.isEmpty && !lib.query.isEmpty { lib.query = ""; lib.reload() }
            }
            .toolbar {
                ToolbarItemGroup {
                    if lib.section == .library && lib.query.isEmpty {
                        Picker("Sort", selection:$lib.order) {
                            Text("Newest").tag("mtime"); Text("Name").tag("name"); Text("Size").tag("size")
                        }.onChange(of:lib.order) { lib.reload() }
                    }
                    Slider(value:$lib.size,in:140...360).frame(width:85).help("Thumbnail size")
                    Button("Refresh",systemImage:"arrow.clockwise") { lib.action("reconcile") }
                    Button("Add folder",systemImage:"folder.badge.plus") { lib.choose() }
                }
            }
        }
    }

    func type(_ name:String,_ symbol:String,_ key:String) -> some View {
        Button {
            lib.kind = lib.kind == key ? "" : key
            lib.scope = nil
            lib.section = .library
            lib.reload()
        } label: {
            HStack {
                Label(name,systemImage:symbol)
                Spacer()
                if lib.kind == key { Image(systemName:"checkmark") }
            }.contentShape(Rectangle())
        }.buttonStyle(.plain)
    }
    func tile(_ item: Asset) -> some View {
        Button { lib.preview = item.url } label: {
            VStack(alignment:.leading) {
                Thumbnail(id:item.has_thumb ? item.id : nil,symbol:item.kind == "audio" ? "waveform" : "doc")
                    .overlay { if item.kind == "video" { Image(systemName:"play.circle.fill").font(.title).foregroundStyle(.white).shadow(radius:4) } }
                Text(item.name).lineLimit(1).truncationMode(.middle).font(.callout)
            }
        }.buttonStyle(.plain).help(item.path).draggable(item.url)
        .contextMenu {
            Button("Open") { NSWorkspace.shared.open(item.url) }
            Button("Show in Finder") { NSWorkspace.shared.activateFileViewerSelecting([item.url]) }
            Button("Copy path") { NSPasteboard.general.clearContents(); NSPasteboard.general.setString(item.path, forType:.string) }
            Menu("Add to Space") {
                ForEach(lib.spaces.filter { !$0.smart }) { space in
                    Button(space.name) { lib.action("projects/\(space.id)/add",["file_ids":[item.id]]) }
                }
            }
        }
    }
    func card(_ label:String,_ count:Int,_ cover:Int?,_ key:String,_ value:String) -> some View {
        Button { lib.navigate(lib.section,to:Scope(label:label,key:key,value:value)) } label: {
            VStack(alignment:.leading) {
                Thumbnail(id:cover,symbol:"folder")
                HStack {
                    Text(label).fontWeight(.medium).lineLimit(1)
                    Spacer()
                    Text(count.formatted()).foregroundStyle(.secondary)
                }
            }
        }.buttonStyle(.plain).help(value)
    }
    var folderGrid: some View {
        let filtered = lib.folders.filter { folderFilter.isEmpty || $0.path.localizedCaseInsensitiveContains(folderFilter) }
        let sorted = filtered.sorted {
            switch folderSort {
            case "Newest": return $0.latest > $1.latest
            case "Name": return URL(fileURLWithPath:$0.path).lastPathComponent.localizedStandardCompare(URL(fileURLWithPath:$1.path).lastPathComponent) == .orderedAscending
            default: return $0.files > $1.files
            }
        }
        return VStack {
            HStack {
                TextField("Filter folders",text:$folderFilter)
                Picker("Sort",selection:$folderSort) { ForEach(["Largest","Newest","Name"],id:\.self) { Text($0) } }
            }
            LazyVGrid(columns:columns,spacing:16) {
                ForEach(sorted) { f in card(URL(fileURLWithPath:f.path).lastPathComponent,f.files,f.covers.first,"directory",f.path) }
            }
        }
    }
    var discover: some View {
        VStack(alignment:.leading,spacing:16) {
            HStack {
                Text("Spaces").font(.title2.bold())
                Button("New space",systemImage:"plus") { creating = true }
            }.alert("New space",isPresented:$creating) {
                TextField("Name",text:$newSpace)
                Button("Create") { lib.action("projects",["name":newSpace]); newSpace = "" }
                Button("Cancel",role:.cancel) {}
            }
            LazyVGrid(columns:columns) {
                ForEach(lib.spaces) { s in card(s.name,s.count,s.cover.first?.id,"project",String(s.id)) }
            }
            Text("Themes").font(.title2.bold())
            LazyVGrid(columns:columns,spacing:16) {
                ForEach(lib.groups) { g in card(g.title,g.count,g.sample.first?.id,"discover",g.key) }
            }
        }
    }
    var duplicates: some View {
        VStack(alignment:.leading,spacing:16) {
            Button("Scan again") { lib.reload(rescan:true) }.disabled(lib.busy)
            if let matches = lib.matches {
                sets("Exact matches",matches.exact)
                sets("Visually similar",matches.visual)
            }
        }
    }
    func sets(_ label:String,_ groups:[[Asset]]) -> some View {
        VStack(alignment:.leading) {
            Text("\(label) · \(groups.count)").font(.title2.bold())
            ForEach(groups.indices,id:\.self) { i in
                LazyVGrid(columns:columns) { ForEach(groups[i]) { tile($0) } }
                Divider()
            }
        }
    }
}
