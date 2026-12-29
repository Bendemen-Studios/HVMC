import SwiftUI
import Combine
import Security
import UIKit

private enum Vault {
    static let service = "nl.hvmc.ios.device"
    static func query(_ name: String) -> [String: Any] {
        [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service, kSecAttrAccount as String: name]
    }
    static func read(_ name: String) throws -> String? {
        var q = query(name); q[kSecReturnData as String] = true; q[kSecMatchLimit as String] = kSecMatchLimitOne
        var item: CFTypeRef?; let status = SecItemCopyMatching(q as CFDictionary, &item)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let bytes = item as? Data, let value = String(data: bytes, encoding: .utf8) else { throw AppError.storage }
        return value
    }
    static func write(_ value: String, _ name: String) throws {
        let q = query(name); let data = Data(value.utf8)
        let result = SecItemUpdate(q as CFDictionary, [kSecValueData as String: data] as CFDictionary)
        if result == errSecItemNotFound {
            var new = q; new[kSecValueData as String] = data; new[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
            guard SecItemAdd(new as CFDictionary, nil) == errSecSuccess else { throw AppError.storage }
        } else if result != errSecSuccess { throw AppError.storage }
    }
    static func clear(_ name: String) { SecItemDelete(query(name) as CFDictionary) }
    static func deviceID() throws -> String {
        if let old = try read("id") { return old }
        let id = UUID().uuidString; try write(id, "id"); return id
    }
}
private enum AppError: Error { case network, storage, invalidCode, invalidToken }
private final class NoRedirect: NSObject, URLSessionTaskDelegate {
    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) { completionHandler(nil) }
}
private enum AccountAPI {
    static let session = URLSession(configuration: .ephemeral, delegate: NoRedirect(), delegateQueue: nil)
    static func request(_ path: String, token: String? = nil, payload: [String: String]? = nil) async throws -> (Int, [String: Any]) {
        guard let url = URL(string: "https://accounts.hvmc.nl" + path) else { throw AppError.network }
        var request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15)
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        if let token { request.setValue(token, forHTTPHeaderField: "x-hvmc-device-token") }
        if let payload { request.httpMethod = "POST"; request.setValue("application/json", forHTTPHeaderField: "Content-Type"); request.httpBody = try JSONSerialization.data(withJSONObject: payload) }
        let (data, response) = try await session.data(for: request)
        guard let http = response as? HTTPURLResponse, data.count < 262144 else { throw AppError.network }
        return (http.statusCode, (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:])
    }
    static func code(_ input: String) throws -> String {
        var value = input.trimmingCharacters(in: .whitespacesAndNewlines)
        if value.hasPrefix("https://") {
            guard let url = URLComponents(string: value), url.host?.lowercased() == "accounts.hvmc.nl", url.path == "/activate.html", url.user == nil, url.port == nil || url.port == 443 else { throw AppError.invalidCode }
            value = url.fragment ?? ""
        }
        value = value.uppercased()
        guard value.range(of: "^[A-Z0-9]{10}$", options: .regularExpression) != nil else { throw AppError.invalidCode }
        return value
    }
    static func versionCode(_ value: String) -> Int? {
        let parts = value.split(separator: ".", omittingEmptySubsequences: false)
        guard parts.count == 2, let major = Int(parts[0]), let minor = Int(parts[1]), major >= 0, major < 10000, minor >= 0, minor < 1000 else { return nil }
        return major * 100000 + minor * 100
    }
}

@MainActor final class LauncherModel: ObservableObject {
    @Published var code = ""
    @Published var statusNL = "Licentie controleren…"
    @Published var statusEN = "Checking license…"
    @Published var authorized = false
    @Published var canActivate = false
    @Published var busy = false
    @Published var updateNL = "Controleer op updates"
    @Published var updateEN = "Check for updates"
    @Published var showMinecraftError = false
    private var running = false
    let version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "0.0"
    func status(_ nl: String, _ en: String, ok: Bool = false, activation: Bool = false) {
        statusNL = nl; statusEN = en; authorized = ok; canActivate = activation
    }
    func activate() async {
        guard !busy else { return }
        busy = true; defer { busy = false }
        do {
            let input = try AccountAPI.code(code)
            let (http, json) = try await AccountAPI.request("/v1/launcher/pc/register", payload: ["clientId": try Vault.deviceID(), "code": input, "name": "HVMC " + UIDevice.current.model])
            guard http == 200, let token = json["deviceToken"] as? String, token.range(of: "^[A-Za-z0-9_-]{20,200}$", options: .regularExpression) != nil else { throw AppError.invalidToken }
            try Vault.write(token, "token"); code = ""
            status("Licentie actief", "License active", ok: true)
        } catch { status("Activeren mislukt. Controleer de code of vraag je beheerder.", "Activation failed. Check the code or contact your administrator.", activation: true) }
    }
    func refresh(open: Bool = false) async {
        guard !busy else { return }
        busy = true; authorized = false; defer { busy = false }
        do {
            guard let token = try Vault.read("token") else { status("Activeer je apparaatlicentie.", "Activate your device license.", activation: true); return }
            let (http, json) = try await AccountAPI.request("/v1/launcher/pc/heartbeat", token: token, payload: ["clientId": try Vault.deviceID(), "osVersion": "iOS " + UIDevice.current.systemVersion, "launcherVersion": version])
            if http == 200, json["ok"] as? Bool == true {
                status("Licentie actief", "License active", ok: true)
                if open, UIApplication.shared.applicationState == .active, let url = URL(string: "minecraft://") {
                    let opened = await UIApplication.shared.open(url)
                    showMinecraftError = !opened
                }
            } else if json["licenseRevoked"] as? Bool == true || (json["codeRequired"] as? Bool == true && json["blocked"] as? Bool != true) {
                Vault.clear("token")
                status("Licentie ingetrokken of ongeldig.", "License revoked or invalid.", activation: true)
            } else { status("Licentie niet beschikbaar. Neem contact op met je beheerder.", "License unavailable. Contact your administrator.") }
        } catch { status("Verbinding of veilige opslag niet beschikbaar.", "Connection or secure storage unavailable.") }
    }
    func checkUpdate() async {
        do {
            let (http, json) = try await AccountAPI.request("/v1/launcher/releases/launcher/current?check=" + UUID().uuidString)
            if http == 200, let selected = json["version"] as? String, json["sourceRef"] as? String == "v" + selected, let next = AccountAPI.versionCode(selected), let local = AccountAPI.versionCode(version), next > local {
                updateNL = "Nieuwere HVMC-versie: \(selected). Installeer via App Store, TestFlight of schoolbeheer zodra beschikbaar."
                updateEN = "Newer HVMC version: \(selected). Install via App Store, TestFlight or school management when available."
            } else { updateNL = "Geen nieuwere centraal gekozen versie."; updateEN = "No newer centrally selected version." }
        } catch { updateNL = "Updatecontrole niet beschikbaar."; updateEN = "Update check unavailable." }
    }
}
struct HomeView: View {
    @StateObject private var model = LauncherModel()
    @AppStorage("english") private var english = false
    @Environment(\.scenePhase) private var scenePhase
    let timer = Timer.publish(every: 15, on: .main, in: .common).autoconnect()
    func tr(_ nl: String, _ en: String) -> String { english ? en : nl }
    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                HStack { Text("HVMC").font(.largeTitle.bold()); Spacer(); Button(english ? "NL" : "EN") { english.toggle() } }
                Text("iOS • v" + model.version).foregroundStyle(.secondary)
                Text(tr(model.statusNL, model.statusEN)).font(.headline)
                if model.canActivate {
                    TextField(tr("Licentiecode of activatielink", "License code or activation link"), text: $model.code).textFieldStyle(.roundedBorder).textInputAutocapitalization(.characters).autocorrectionDisabled()
                    Button(tr("Licentie activeren", "Activate license")) { Task { await model.activate() } }.buttonStyle(.borderedProminent).disabled(model.busy)
                }
                Button(tr("Licentie controleren", "Check license")) { Task { await model.refresh() } }.buttonStyle(.bordered).disabled(model.busy)
                Button(tr("Minecraft openen", "Open Minecraft")) { Task { await model.refresh(open: true) } }.buttonStyle(.borderedProminent).disabled(!model.authorized || model.busy)
                Text(tr("Minecraft Bedrock moet apart geïnstalleerd zijn. Gebruik je eigen Microsoft-account; de Java-accountpool werkt niet in de officiële mobiele Minecraft-app.", "Minecraft Bedrock must be installed separately. Use your own Microsoft account; the Java account pool cannot sign into the official mobile Minecraft app.")).font(.subheadline).foregroundStyle(.secondary)
                Divider()
                Text(tr(model.updateNL, model.updateEN)).font(.subheadline)
                Button(tr("Controleren op updates", "Check for updates")) { Task { await model.checkUpdate() } }.buttonStyle(.bordered)
                Link("hvmc.nl", destination: URL(string: "https://hvmc.nl/")!)
            }.tint(Color(red: 0.72, green: 0.51, blue: 0.13)).padding(24).frame(maxWidth: 620)
        }.frame(maxWidth: .infinity).background(Color(red: 0.97, green: 0.96, blue: 0.93))
        .task { await model.refresh(); await model.checkUpdate() }
        .onReceive(timer) { _ in if scenePhase == .active { Task { await model.refresh() } } }
        .onChange(of: scenePhase) { phase in if phase == .active { Task { await model.refresh(); await model.checkUpdate() } } }
        .alert(tr("Minecraft niet beschikbaar", "Minecraft unavailable"), isPresented: $model.showMinecraftError) { Button("OK", role: .cancel) {} } message: { Text(tr("Start de apart geïnstalleerde Minecraft-app vanuit je beginscherm.", "Open the separately installed Minecraft app from your home screen.")) }
    }
}
@main struct HVMCApp: App { var body: some Scene { WindowGroup { HomeView() } } }
