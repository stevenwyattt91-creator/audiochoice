import AuthenticationServices
import Foundation

struct AuthUser: Codable {
    let id: UUID
    let email: String
    let displayName: String
    let provider: String
}

struct AuthResponse: Codable {
    let accessToken: String
    let expiresAt: Date
    let user: AuthUser
}

/// Whether a referral code names an active affiliate, checked from the sign-up screen before an
/// account is created.
///
/// Deliberately thin -- true or false only. Nothing here identifies which affiliate a code belongs
/// to, so entering a stranger's code cannot be used to learn anything about them.
struct ReferralCodeCheck: Codable {
    let valid: Bool
}

enum AuthenticationError: LocalizedError {
    case missingServer
    case rejected(String)
    case invalidAppleCredential
    case invalidGoogleCredential
    case googleNotConfigured
    case noPresentationContext

    var errorDescription: String? {
        switch self {
        case .missingServer: "Add the AudioChoice server address under Cloud Connection first."
        case let .rejected(message): message
        case .invalidAppleCredential: "Apple did not return a usable sign-in credential."
        case .invalidGoogleCredential: "Google did not return a usable sign-in credential."
        case .googleNotConfigured: "Google sign-in has not been connected to this iOS app yet."
        case .noPresentationContext: "Google sign-in could not open from this screen. Please try again."
        }
    }
}

struct AuthenticationClient {
    private let baseURL: URL

    init() throws {
        let savedAddress = UserDefaults.standard.string(forKey: "cloudBaseURL")?
            .trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let bundledAddress = (Bundle.main.object(forInfoDictionaryKey: "AudioChoiceAPIBaseURL") as? String)?
            .trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        // Shipped builds use their bundled API endpoint. The saved value remains
        // a fallback for local development builds that do not bundle one.
        let address = bundledAddress.isEmpty ? savedAddress : bundledAddress
        guard let url = URL(string: address), !address.isEmpty else { throw AuthenticationError.missingServer }
        baseURL = url
    }

    /// Creates an account.
    ///
    /// No display name is sent. The server treats it as optional and derives one from the address, so
    /// sending an empty string would store a blank name where a derived one is better.
    ///
    /// An unknown or mistyped referral code is never rejected here or on the server -- it attributes
    /// what it can and otherwise silently ignores it, so a typo in an optional field is never the
    /// reason an account fails to create.
    func register(email: String, password: String, referralCode: String = "") async throws -> AuthResponse {
        let trimmedCode = referralCode.trimmingCharacters(in: .whitespacesAndNewlines)
        var fields: [String: String] = ["email": email, "password": password]
        if !trimmedCode.isEmpty { fields["referralCode"] = trimmedCode }
        return try await post(fields, path: "v1/auth/register")
    }

    /// Whether a referral code is currently accepted, checked before an account is created.
    func checkReferralCode(_ code: String) async throws -> ReferralCodeCheck {
        var request = URLRequest(url: url(for: "v1/referrals/check")
            .appending(queryItems: [URLQueryItem(name: "code", value: code)]))
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        let (data, response) = try await URLSession.shared.data(for: request)
        guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
            return ReferralCodeCheck(valid: false)
        }
        return (try? JSONDecoder().decode(ReferralCodeCheck.self, from: data)) ?? ReferralCodeCheck(valid: false)
    }

    /// Asks for a reset code to be emailed.
    ///
    /// Accepted whether or not the address has an account, deliberately: answering differently would
    /// tell anyone who asks which addresses are registered here. So a listener who mistypes their
    /// email is told the same thing as one who did not, and the only honest instruction is to check
    /// the inbox they meant to use.
    func requestPasswordReset(email: String) async throws {
        _ = try await postAction(["email": email], path: "v1/auth/password-reset/request")
    }

    /// Sets a new password using the emailed code.
    func confirmPasswordReset(code: String, newPassword: String) async throws {
        _ = try await postAction(
            ["token": code, "newPassword": newPassword],
            path: "v1/auth/password-reset/confirm"
        )
    }

    func login(email: String, password: String) async throws -> AuthResponse {
        try await post(["email": email, "password": password], path: "v1/auth/login")
    }

    /// Permanently deletes the signed-in account and everything tied to it: library, bookmarks,
    /// filter settings, entitlements, and any active subscription's server-side record. Does not
    /// cancel an Apple subscription automatically -- that is managed through the listener's own
    /// Apple ID subscription settings, since only Apple can stop the billing itself.
    func deleteAccount(accessToken: String) async throws {
        var request = URLRequest(url: url(for: "v1/account"))
        request.httpMethod = "DELETE"
        request.setValue("Bearer \(accessToken)", forHTTPHeaderField: "Authorization")
        let (data, response) = try await URLSession.shared.data(for: request)
        guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
            let message = (try? JSONDecoder().decode(ServerMessage.self, from: data).error)
                ?? "This account could not be deleted."
            throw AuthenticationError.rejected(message)
        }
    }

    func signInWithApple(credential: ASAuthorizationAppleIDCredential) async throws -> AuthResponse {
        guard let code = credential.authorizationCode.flatMap({ String(data: $0, encoding: .utf8) }) else {
            throw AuthenticationError.invalidAppleCredential
        }
        let token = credential.identityToken.flatMap { String(data: $0, encoding: .utf8) }
        let name = [credential.fullName?.givenName, credential.fullName?.familyName]
            .compactMap { $0 }.joined(separator: " ")
        return try await post(
            ExternalRequest(provider: "apple", authorizationCode: code, identityToken: token, displayName: name),
            path: "v1/auth/external"
        )
    }

    func signInWithGoogle(
        authorizationCode: String,
        identityToken: String,
        displayName: String?
    ) async throws -> AuthResponse {
        guard !identityToken.isEmpty else { throw AuthenticationError.invalidGoogleCredential }
        return try await post(
            ExternalRequest(
                provider: "google",
                authorizationCode: authorizationCode,
                identityToken: identityToken,
                displayName: displayName
            ),
            path: "v1/auth/external"
        )
    }

    /// Posts to an endpoint that returns an acknowledgement rather than a session.
    ///
    /// Separate from `post` because that decodes an `AuthResponse`, and a reset neither creates nor
    /// returns one -- reusing it would fail to decode a perfectly successful reply.
    private func postAction<Input: Encodable>(_ value: Input, path: String) async throws -> Data {
        var request = URLRequest(url: url(for: path))
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONEncoder().encode(value)
        let (data, response) = try await URLSession.shared.data(for: request)
        guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
            let message = (try? JSONDecoder().decode(ServerMessage.self, from: data).error)
                ?? "That request was not accepted."
            throw AuthenticationError.rejected(message)
        }
        return data
    }

    private func url(for path: String) -> URL {
        path.split(separator: "/").reduce(baseURL) { $0.appendingPathComponent(String($1)) }
    }

    private func post<Input: Encodable>(_ value: Input, path: String) async throws -> AuthResponse {
        let url = path.split(separator: "/").reduce(baseURL) { $0.appendingPathComponent(String($1)) }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONEncoder().encode(value)
        let (data, response) = try await URLSession.shared.data(for: request)
        guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
            let message = (try? JSONDecoder().decode(ServerMessage.self, from: data).error) ?? "Sign in was not accepted."
            throw AuthenticationError.rejected(message)
        }
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return try decoder.decode(AuthResponse.self, from: data)
    }

    private struct ExternalRequest: Encodable {
        let provider: String
        let authorizationCode: String
        let identityToken: String?
        let displayName: String?
    }
    private struct ServerMessage: Decodable { let error: String }
}

@MainActor
final class AuthSession: ObservableObject {
    static let shared = AuthSession()
    @Published private(set) var user: AuthUser?
    /// Set once by expireSession() and read by AccountScreen the next time it appears, so the
    /// sign-in screen can say why the listener is looking at it rather than leaving that to the
    /// generic "error 401" a failed request already showed moments earlier.
    @Published private(set) var sessionExpiredMessage: String?
    private let userKey = "authenticatedUser"

    private init() {
        let token = CloudCredentialStore.loadToken()
            .trimmingCharacters(in: .whitespacesAndNewlines)
        if !token.isEmpty,
           let data = UserDefaults.standard.data(forKey: userKey) {
            user = try? JSONDecoder().decode(AuthUser.self, from: data)
        } else {
            UserDefaults.standard.removeObject(forKey: userKey)
        }
    }

    func accept(_ response: AuthResponse) {
        CloudCredentialStore.saveToken(response.accessToken)
        user = response.user
        if let data = try? JSONEncoder().encode(response.user) { UserDefaults.standard.set(data, forKey: userKey) }
    }

    func signOut() {
        // The client and the device token are captured before the credential is cleared, because the
        // unregister request needs the very session and token that are about to be discarded. Fired
        // afterwards rather than awaited: signing out must not hang on the network, and a device
        // that fails to unregister here is dropped server-side the next time APNs reports it gone.
        let client = try? CloudScanClient.configured()
        let deviceToken = PushNotificationRegistrar.shared.storedDeviceToken
        PushNotificationRegistrar.shared.forgetDeviceToken()
        CloudCredentialStore.saveToken("")
        UserDefaults.standard.removeObject(forKey: userKey)
        // This device caches the last access answer so an unreachable server cannot revoke a
        // subscription it simply failed to confirm. That cache belongs to the account being signed
        // out, so it goes with the session rather than waiting for the next account to overwrite it.
        PurchaseManager.shared.forgetAccess()
        user = nil
        if let client, let deviceToken {
            Task { try? await client.unregisterPushDevice(token: deviceToken) }
        }
    }

    /// Called when the server answers 401 to a request this device believed was signed in.
    ///
    /// Not a call to signOut(): that also fires a push-unregister request against the very
    /// token that was just rejected, which would only fail the same way again for no benefit --
    /// the server has already forgotten this session, there is nothing left to tell it. Only the
    /// local, already-dead credential needs clearing here, plus a message explaining why the
    /// listener has been returned to the sign-in screen, which a bare "error 401" never did.
    func expireSession() {
        guard user != nil else { return }
        CloudCredentialStore.saveToken("")
        UserDefaults.standard.removeObject(forKey: userKey)
        sessionExpiredMessage = "Your session expired. Please sign in again."
        user = nil
    }

    /// Read once by AccountScreen when it appears, so the message is shown exactly once rather
    /// than persisting through an unrelated later sign-in attempt's own error display.
    func consumeSessionExpiredMessage() -> String? {
        defer { sessionExpiredMessage = nil }
        return sessionExpiredMessage
    }

    /// Deletes the account on the server, then clears this device the same way `signOut()` does.
    ///
    /// Unlike `signOut()`, a failure here must not clear the local session -- that would tell the
    /// listener their account is gone when it is not, leaving them signed out of an account that
    /// still exists with no way back in except signing in again.
    func deleteAccount() async throws {
        let token = CloudCredentialStore.loadToken().trimmingCharacters(in: .whitespacesAndNewlines)
        guard !token.isEmpty else { throw AuthenticationError.missingServer }
        try await AuthenticationClient().deleteAccount(accessToken: token)
        signOut()
    }
}
