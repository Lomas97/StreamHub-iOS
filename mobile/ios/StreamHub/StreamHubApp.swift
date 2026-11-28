import SwiftUI
import WebKit

@main
struct StreamHubApp: App {
    var body: some Scene {
        WindowGroup { StreamHubScreen() }
    }
}

private struct StreamHubScreen: View {
    @AppStorage("streamhub.server") private var server = ""
    @State private var draft = ""
    @State private var showSettings = false
    @State private var invalidAddress = false

    var body: some View {
        NavigationStack {
            Group {
                if let url = Self.origin(server) {
                    StreamHubWebView(url: url)
                        .id(url)
                } else {
                    VStack(spacing: 16) {
                        Image(systemName: "tv")
                            .font(.system(size: 45))
                            .accessibilityHidden(true)
                        Text("Conecta con tu StreamHub")
                            .font(.title2.weight(.semibold))
                        Button("Añadir servidor", action: editServer)
                            .buttonStyle(.borderedProminent)
                    }
                    .padding()
                }
            }
            .navigationTitle("StreamHub")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarTrailing) {
                    Button(action: editServer) {
                        Image(systemName: "gearshape")
                            .accessibilityLabel("Servidor StreamHub")
                    }
                }
            }
            .sheet(isPresented: $showSettings) {
                NavigationStack {
                    Form {
                        TextField("https://equipo.red.ts.net", text: $draft)
                            .keyboardType(.URL)
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
                        if invalidAddress {
                            Text("Introduce una dirección HTTPS sin ruta ni credenciales.")
                                .foregroundStyle(.red)
                        }
                    }
                    .navigationTitle("Servidor StreamHub")
                    .navigationBarTitleDisplayMode(.inline)
                    .toolbar {
                        ToolbarItem(placement: .cancellationAction) {
                            Button("Cancelar") { showSettings = false }
                        }
                        ToolbarItem(placement: .confirmationAction) {
                            Button("Conectar") {
                                guard let url = Self.origin(draft) else {
                                    invalidAddress = true
                                    return
                                }
                                server = url.absoluteString
                                showSettings = false
                            }
                        }
                    }
                }
            }
        }
    }

    private func editServer() {
        draft = server
        invalidAddress = false
        showSettings = true
    }

    private static func origin(_ input: String) -> URL? {
        guard var parts = URLComponents(string: input.trimmingCharacters(in: .whitespacesAndNewlines)),
              parts.scheme?.lowercased() == "https", let host = parts.host, !host.isEmpty,
              parts.user == nil, parts.password == nil, parts.query == nil, parts.fragment == nil,
              parts.path.isEmpty || parts.path == "/" else { return nil }
        parts.path = ""
        return parts.url
    }
}

private struct StreamHubWebView: UIViewRepresentable {
    let url: URL

    func makeCoordinator() -> NavigationGuard { NavigationGuard(origin: url) }

    func makeUIView(context: Context) -> WKWebView {
        let configuration = WKWebViewConfiguration()
        configuration.allowsInlineMediaPlayback = true
        configuration.allowsAirPlayForMediaPlayback = true
        configuration.allowsPictureInPictureMediaPlayback = true
        let webView = WKWebView(frame: .zero, configuration: configuration)
        webView.navigationDelegate = context.coordinator
        webView.allowsBackForwardNavigationGestures = true
        webView.load(URLRequest(url: url))
        return webView
    }

    func updateUIView(_ uiView: WKWebView, context: Context) {}

    final class NavigationGuard: NSObject, WKNavigationDelegate {
        let origin: URL

        init(origin: URL) { self.origin = origin }

        func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction,
                     decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
            guard let frame = action.targetFrame else {
                decisionHandler(.cancel)
                return
            }
            if !frame.isMainFrame {
                decisionHandler(.allow)
                return
            }
            let target = action.request.url
            let allowed = target?.scheme?.lowercased() == "https" &&
                target?.host?.lowercased() == origin.host?.lowercased() &&
                (target?.port ?? 443) == (origin.port ?? 443) && target?.user == nil && target?.password == nil
            decisionHandler(allowed ? .allow : .cancel)
        }
    }
}
