import Foundation

enum SyncChecks {
    static func run(key: String) async {
        do {
            let skill = SkillReport(character: "Demo Angler", profession: 356, skill: 45, max: 75, seen: 1_700_000_000_000)
            let input = UploadFiles(snapshotAt: 1_700_000_100_000, recipes: "recipe fixture",
                                    skills: [skill], loot: "loot fixture")
            let oldReport = try JSONDecoder().decode(SyncReport.self, from: Data(#"{"loot":{"added":1,"duplicates":0},"recipeHash":"old"}"#.utf8))
            var requests = [String]()
            let transport: Tracker.Transport = { request in
                let route = request.url!.lastPathComponent
                let method = request.httpMethod!
                requests.append(method + " " + route)
                precondition(request.url?.host == "forever.titan-guild.com.au")
                precondition(request.value(forHTTPHeaderField: "Authorization") == "Bearer " + key)
                precondition(request.value(forHTTPHeaderField: "Cookie") == nil)
                if method == "GET" {
                    precondition(route == "loot-history" && request.httpBody == nil)
                    return reply(request, status: 204, headers: ["X-TitanTools-Guild-Sync": "1"])
                }
                precondition(method == "POST")
                let payload = try JSONSerialization.jsonObject(with: request.httpBody!) as! [String: Any]
                switch route {
                case "profession-sync":
                    precondition(payload["snapshotAt"] as? Int64 == input.snapshotAt)
                    precondition(payload["text"] as? String == input.recipes)
                    return reply(request, body: #"{"saved":1,"unchanged":0,"held":0,"skipped":[]}"#)
                case "skills":
                    precondition(payload.count == 1)
                    let rows = payload["reports"] as! [[String: Any]]
                    precondition(rows.count == 1 && rows[0]["character"] as? String == skill.character)
                    precondition(rows[0]["profession"] as? Int == skill.profession && rows[0]["skill"] as? Int == skill.skill)
                    precondition(rows[0]["max"] as? Int == skill.max && rows[0]["seen"] as? Int64 == skill.seen)
                    return reply(request, body: #"{"saved":1,"unchanged":0,"skipped":[]}"#)
                case "loot-history":
                    precondition(request.value(forHTTPHeaderField: "X-TitanTools-Loot-Review") == "1")
                    precondition(payload.count == 1 && payload["text"] as? String == input.loot)
                    return reply(request, body: #"{"added":0,"duplicates":1,"dismissed":0,"recovered":1}"#)
                default:
                    fatalError("Unexpected fixture URL")
                }
            }
            let initial = try await Tracker.sync(data: input, key: key, previous: oldReport, transport: transport)
            precondition(requests == ["POST profession-sync", "POST skills", "GET loot-history", "POST loot-history"])
            precondition(initial.recipe?.saved == 1 && initial.skills?.saved == 1 && initial.loot?.recovered == 1)
            precondition(initial.lastSuccessfulCheck != nil && initial.checkedNoChanges == false)
            requests.removeAll()
            let repeatCheck = try await Tracker.sync(data: input, key: key, previous: initial, transport: transport)
            precondition(requests.isEmpty && repeatCheck.checkedNoChanges == true && repeatCheck.lastSuccessfulCheck != nil)

            let noSkills = try await Tracker.sync(data: input, key: key, previous: SyncReport()) { request in
                if request.url?.lastPathComponent == "skills" {
                    return reply(request, body: #"{"saved":0,"unchanged":0,"skipped":[]}"#)
                }
                return try await transport(request)
            }
            precondition(noSkills.skillError != nil && noSkills.loot?.duplicates == 1 && noSkills.lastSuccessfulCheck == nil)
            let oldServer = try await Tracker.sync(data: input, key: key, previous: SyncReport()) { request in
                if request.url?.lastPathComponent == "loot-history" {
                    precondition(request.httpMethod == "GET", "Loot must stay local without server capability")
                    return reply(request, status: 204, headers: ["X-TitanTools-Loot-Review": "1"])
                }
                return try await transport(request)
            }
            precondition(oldServer.lootError != nil && oldServer.loot == nil && oldServer.skills?.saved == 1)
            print("macOS guild recipes, skill reports, protected loot, retries and unchanged-check tests passed.")
        } catch {
            fatalError("Mac sync fixture failed: \(error)")
        }
    }

    private static func reply(_ request: URLRequest, status: Int = 200, headers: [String: String] = [:],
                              body: String = "") -> (Data, HTTPURLResponse) {
        (Data(body.utf8), HTTPURLResponse(url: request.url!, statusCode: status, httpVersion: nil, headerFields: headers)!)
    }
}
