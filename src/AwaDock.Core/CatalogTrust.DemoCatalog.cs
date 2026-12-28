namespace AwaDock.Core;

public static partial class CatalogTrust
{
    // 由演示密钥预签名的内置演示目录；仓库不保存私钥，仅在测试中可用同名私钥重签。
    const string DemoCatalogSignedJson = """
{
  "version": "1",
  "name": "AwaDock 演示能力目录",
  "generatedAt": "2026-12-25",
  "packs": [
    {
      "id": "filesystem-mcp",
      "name": "Filesystem MCP",
      "description": "本地文件系统 MCP 服务器（npx @modelcontextprotocol/server-filesystem），让 Agent 按需读取与检索工作区文件。",
      "kind": "mcp",
      "version": "1.0.0",
      "author": "AwaDock",
      "homepage": "",
      "sizeBytes": 0,
      "sha256": "c0a9bdd49d22c1c14dbe9f234c8438ca7a6ac633c22a17dc816fefe2b34e41a5",
      "plugin": "",
      "tags": [
        "mcp",
        "files",
        "local"
      ],
      "files": [],
      "mcp": {
        "name": "filesystem-mcp",
        "transport": "local",
        "url": "",
        "enabled": true,
        "command": [
          "npx",
          "-y",
          "@modelcontextprotocol/server-filesystem",
          "."
        ],
        "environment": {},
        "headers": {}
      }
    },
    {
      "id": "context7-mcp",
      "name": "Context7 文档 MCP",
      "description": "远程 Context7 MCP 服务，按需查询开源库与框架的最新文档。",
      "kind": "mcp",
      "version": "1.0.0",
      "author": "AwaDock",
      "homepage": "",
      "sizeBytes": 0,
      "sha256": "e1b4518b54c4dea449addc030c91b68615dcebd34a16f0776603f630935cfad2",
      "plugin": "",
      "tags": [
        "mcp",
        "docs",
        "remote"
      ],
      "files": [],
      "mcp": {
        "name": "context7-mcp",
        "transport": "remote",
        "url": "https://mcp.context7.com/mcp",
        "enabled": true,
        "command": [],
        "environment": {},
        "headers": {}
      }
    },
    {
      "id": "code-review-skill",
      "name": "Code Review 技能",
      "description": "审查当前改动，标注性能、并发与边界风险，并给出可执行的修复建议。",
      "kind": "skill",
      "version": "1.0.0",
      "author": "AwaDock",
      "homepage": "",
      "sizeBytes": 320,
      "sha256": "269667f73f83ad18fb6070a68ac9ba773eceda12ad4634a3d75569e9d08af3a1",
      "plugin": "",
      "tags": [
        "skill",
        "review"
      ],
      "files": [
        {
          "path": ".opencode/skills/code-review/SKILL.md",
          "url": "",
          "sha256": "269667f73f83ad18fb6070a68ac9ba773eceda12ad4634a3d75569e9d08af3a1",
          "sizeBytes": 320,
          "content": "---\r\nname: code-review\r\ndescription: 审查当前改动，指出风险与可执行的修复建议\r\n---\r\n# Code Review\r\n\r\n1. 先阅读 `git diff` 与相关测试，确认改动范围。\r\n2. 重点标注正确性、并发、边界条件与性能风险。\r\n3. 给出最小可执行的修复建议，并补充回归测试。"
        }
      ]
    },
    {
      "id": "git-guard-skill",
      "name": "Git Guard 技能",
      "description": "提交前检查工作区，避免误提交敏感文件、构建产物或无关改动。",
      "kind": "skill",
      "version": "1.0.0",
      "author": "AwaDock",
      "homepage": "",
      "sizeBytes": 322,
      "sha256": "d071893b65b28170f2287510da996bbb448b3b5a5830b4f45a86610e29cdc2ca",
      "plugin": "",
      "tags": [
        "skill",
        "git"
      ],
      "files": [
        {
          "path": ".opencode/skills/git-guard/SKILL.md",
          "url": "",
          "sha256": "d071893b65b28170f2287510da996bbb448b3b5a5830b4f45a86610e29cdc2ca",
          "sizeBytes": 322,
          "content": "---\r\nname: git-guard\r\ndescription: 提交前检查工作区状态，避免误提交敏感文件或无关改动\r\n---\r\n# Git Guard\r\n\r\n1. 运行 `git status` 与 `git diff --stat` 检查工作区。\r\n2. 确认没有把密钥、构建产物或临时文件加入提交。\r\n3. 只在用户明确要求时执行提交或推送。"
        }
      ]
    },
    {
      "id": "release-notes-skill",
      "name": "Release Notes 技能",
      "description": "按新增功能 / 修复 / 内部改进分组，根据提交记录生成发布说明。",
      "kind": "skill",
      "version": "1.0.0",
      "author": "AwaDock",
      "homepage": "",
      "sizeBytes": 244,
      "sha256": "b0af887d615003b937f81328c0b38742fd3265231d5f6ccb55c3979dd492b215",
      "plugin": "",
      "tags": [
        "skill",
        "docs",
        "release"
      ],
      "files": [
        {
          "path": ".opencode/skills/release-notes/SKILL.md",
          "url": "",
          "sha256": "b0af887d615003b937f81328c0b38742fd3265231d5f6ccb55c3979dd492b215",
          "sizeBytes": 244,
          "content": "---\r\nname: release-notes\r\ndescription: 根据 Git 提交与改动生成结构化发布说明\r\n---\r\n# Release Notes\r\n\r\n按「新增功能 / 修复 / 内部改进」分组整理提交记录，每条说明写清用户影响与升级注意事项。"
        }
      ]
    },
    {
      "id": "opencode-notify",
      "name": "OpenCode Notify 插件",
      "description": "在 opencode.json 的 plugin 数组中启用 opencode-notify 桌面通知插件。",
      "kind": "plugin",
      "version": "1.0.0",
      "author": "AwaDock",
      "homepage": "",
      "sizeBytes": 0,
      "sha256": "fdba905904992be819ab9ea48613e6d7c922f834c57e4e427770550deeac768f",
      "plugin": "opencode-notify",
      "tags": [
        "plugin",
        "notify"
      ],
      "files": []
    },
    {
      "id": "gitlab-workflow-bundle",
      "name": "GitLab 工作流组合包",
      "description": "组合安装 GitLab 工作流技能与 opencode-gitlab 插件，一步补齐分支、提交与合并请求能力。",
      "kind": "bundle",
      "version": "1.0.0",
      "author": "AwaDock",
      "homepage": "",
      "sizeBytes": 325,
      "sha256": "9377c039da6a86ece962abb37f7f4582942b58d63c53f57eeffef859e9cee101",
      "plugin": "opencode-gitlab",
      "tags": [
        "bundle",
        "gitlab",
        "skill",
        "plugin"
      ],
      "files": [
        {
          "path": ".opencode/skills/gitlab-workflow/SKILL.md",
          "url": "",
          "sha256": "19d46ca3d30a0e4d905763ba7ffdb4fcfd45491fc3370320499866fea3e2a88e",
          "sizeBytes": 325,
          "content": "---\r\nname: gitlab-workflow\r\ndescription: 在 GitLab 项目里创建分支、提交与合并请求的标准流程\r\n---\r\n# GitLab Workflow\r\n\r\n1. 从 `origin/feature/union_test` 切出需求分支。\r\n2. 提交前运行相关测试并检查 `git diff`。\r\n3. 推送分支并在合并请求里写清变更范围与验证结果。"
        }
      ]
    },
    {
      "id": "broken-demo-skill",
      "name": "故障演练能力包",
      "description": "故意在安装时失败的演示包，用来验证错误提示、进度与界面保持可用。",
      "kind": "skill",
      "version": "1.0.0",
      "author": "AwaDock",
      "homepage": "",
      "sizeBytes": 226,
      "sha256": "ec870b304a496ca4c87203074d730f6b42d3088c7393713a5ed53edc8028113a",
      "plugin": "",
      "tags": [
        "demo",
        "failure"
      ],
      "files": [
        {
          "path": ".opencode/skills/broken-demo/SKILL.md",
          "url": "",
          "sha256": "ec870b304a496ca4c87203074d730f6b42d3088c7393713a5ed53edc8028113a",
          "sizeBytes": 226,
          "content": "---\r\nname: broken-demo\r\ndescription: 故障演练包：安装时会返回模拟错误，用于验证错误提示与界面可用性\r\n---\r\n# Broken Demo\r\n\r\n这个能力包仅用于演示安装失败时的错误提示与回滚。"
        }
      ]
    }
  ],
  "trust": {
    "algorithm": "ecdsa-p256-sha256",
    "keyId": "awadock-demo-2026",
    "signature": "m9LHRqX59Q8nDEuEu12HCGFB1wEz5lITewTWJ4b497Olo37YfJn1WtCuT/SkY8jMJu0E0N2UfnoTpZb7bsDbdQ=="
  }
}
""";
}
