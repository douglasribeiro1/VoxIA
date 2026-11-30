import Foundation
import Security

/// Guarda a chave da Groq.
/// - Modo portátil (pasta "data" ao lado do VoxIA.app): a chave fica em data/credentials.dat e vai junto
///   com a pasta para outro Mac, sem precisar digitá-la de novo. Quem tiver a pasta "data" tem a chave.
/// - Modo normal: a chave fica no Keychain do macOS (com o arquivo como reserva se o Keychain falhar).
public class SecureCredentialService {
    private static let serviceName = "com.voxia.mac"
    private static let accountName = "GroqApiKey"

    public static func saveApiKey(_ apiKey: String) {
        let clean = apiKey.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !clean.isEmpty, let data = clean.data(using: .utf8) else {
            deleteApiKey()
            return
        }

        if AppPathService.isPortableMode {
            // Na pasta do app: é o que torna a cópia portátil.
            writeFile(data)
            Logger.info("Groq API key saved in the portable data folder.")
        }

        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: serviceName,
            kSecAttrAccount as String: accountName
        ]

        SecItemDelete(query as CFDictionary)

        var newQuery = query
        newQuery[kSecValueData as String] = data

        let status = SecItemAdd(newQuery as CFDictionary, nil)
        if status == errSecSuccess {
            Logger.info("Groq API key saved to macOS Keychain.")
        } else if !AppPathService.isPortableMode {
            // Local file fallback if Keychain is unavailable
            writeFile(data)
            Logger.info("Groq API key saved to file storage fallback.")
        }
    }

    public static func getApiKey() -> String {
        // Modo portátil: a chave da pasta "data" vale primeiro (pode ter vindo de outro Mac).
        if AppPathService.isPortableMode, let key = readFile() {
            return key
        }

        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: serviceName,
            kSecAttrAccount as String: accountName,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne
        ]

        var item: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &item)

        if status == errSecSuccess, let data = item as? Data, let key = String(data: data, encoding: .utf8), !key.isEmpty {
            if AppPathService.isPortableMode {
                // Chave salva só no Keychain por uma versão anterior: copia para a pasta "data".
                writeFile(data)
                Logger.info("Groq API key copied from Keychain to the portable data folder.")
            }
            return key
        }

        // Fallback check in local file
        if let key = readFile() {
            return key
        }

        return ""
    }

    public static func deleteApiKey() {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: serviceName,
            kSecAttrAccount as String: accountName
        ]
        SecItemDelete(query as CFDictionary)
        try? FileManager.default.removeItem(at: AppPathService.credentialsFilePath)
    }

    private static func writeFile(_ data: Data) {
        do {
            try data.base64EncodedString().write(to: AppPathService.credentialsFilePath, atomically: true, encoding: .utf8)
        } catch {
            Logger.error("Failed to write Groq API key file", error: error)
        }
    }

    private static func readFile() -> String? {
        let url = AppPathService.credentialsFilePath
        guard FileManager.default.fileExists(atPath: url.path),
              let encoded = try? String(contentsOf: url, encoding: .utf8),
              let data = Data(base64Encoded: encoded.trimmingCharacters(in: .whitespacesAndNewlines)),
              let key = String(data: data, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines),
              !key.isEmpty else {
            return nil
        }
        return key
    }
}
