module Janus.App.ProviderPresets

open System
open System.Collections.Generic
open System.Text
open Janus.Runtime

type PresetModel =
    { Id: string
      Name: string
      ContextWindow: int option
      ThinkingLevels: string list
      DefaultThinking: string option }

type Variant =
    { Key: string
      Label: string
      ProviderName: string
      SuggestedId: string
      BaseUrl: string
      Website: string
      KeyUrl: string
      HelperNote: string
      EnvNames: string list
      PilotId: string option
      Models: PresetModel list }

type Preset =
    { Id: string
      Name: string
      BadgeText: string
      BadgeHex: string
      Category: string
      Domain: string
      Aliases: string list
      Variants: Variant list }

let vendorCategory = "模型厂商"
let thirdPartyCategory = "第三方平台"
let cloudCategory = "云服务商"
let localCategory = "本地服务"

let categories = [ vendorCategory; thirdPartyCategory; cloudCategory; localCategory ]

let private pm id name contextWindow thinkingLevels defaultThinking : PresetModel =
    { Id = id
      Name = name
      ContextWindow = contextWindow
      ThinkingLevels = thinkingLevels
      DefaultThinking = defaultThinking }

let private simpleModel id name contextWindow =
    pm id name contextWindow [] None

let private variant key label providerName suggestedId baseUrl website keyUrl helperNote envNames pilotId models : Variant =
    { Key = key
      Label = label
      ProviderName = providerName
      SuggestedId = suggestedId
      BaseUrl = baseUrl
      Website = website
      KeyUrl = keyUrl
      HelperNote = helperNote
      EnvNames = envNames
      PilotId = pilotId
      Models = models }

let private preset id name badgeText badgeHex category domain aliases variants : Preset =
    { Id = id
      Name = name
      BadgeText = badgeText
      BadgeHex = badgeHex
      Category = category
      Domain = domain
      Aliases = aliases
      Variants = variants }

let private openCodeGoModels =
    [ pm "glm-5.3" "GLM 5.3" (Some 1_000_000) [ "low"; "high"; "max" ] (Some "high")
      pm "glm-5.3-flash" "GLM 5.3 Flash" (Some 1_000_000) [ "low"; "high"; "max" ] (Some "high")
      pm "kimi-k3.1-pro" "Kimi K3.1 Pro" (Some 1_048_576) [ "low"; "high"; "max" ] None
      simpleModel "deepseek-v4.1-flash" "DeepSeek V4.1 Flash" (Some 1_000_000)
      simpleModel "mimo-v2.6-pro" "MiMo V2.6 Pro" (Some 1_048_576)
      pm "hy3" "Hy3" (Some 256_000) [ "none"; "low"; "high" ] (Some "none") ]

let private openAiModels =
    [ pm "gpt-5.4-mini" "GPT-5.4 Mini" (Some 400_000) [ "none"; "low"; "medium"; "high" ] (Some "none")
      pm "gpt-5.4" "GPT-5.4" (Some 400_000) [ "low"; "medium"; "high"; "xhigh" ] (Some "medium")
      pm "o4-mini" "o4-mini" (Some 400_000) [ "low"; "medium"; "high"; "xhigh" ] (Some "medium")
      simpleModel "gpt-4.1" "GPT-4.1" (Some 1_047_576) ]

let private deepSeekModels =
    [ simpleModel "deepseek-flash" "DeepSeek Flash" (Some 1_000_000)
      simpleModel "deepseek-chat" "DeepSeek Chat" (Some 128_000)
      simpleModel "deepseek-reasoner" "DeepSeek Reasoner" (Some 128_000) ]

let private zhipuModels =
    [ pm "glm-5.3" "GLM 5.3" (Some 1_000_000) [ "low"; "medium"; "high" ] None
      pm "glm-5.3-flash" "GLM 5.3 Flash" (Some 1_000_000) [ "low"; "medium"; "high" ] None ]

let private kimiModels =
    [ pm "kimi-k3.1-pro" "Kimi K3.1 Pro" (Some 1_048_576) [ "low"; "medium"; "high"; "max" ] None
      pm "kimi-k3" "Kimi K3" (Some 1_048_576) [ "low"; "medium"; "high"; "max" ] None
      simpleModel "kimi-k2.5" "Kimi K2.5" (Some 262_144) ]

let private qwenModels =
    [ simpleModel "qwen4-max" "Qwen4 Max" (Some 1_000_000)
      simpleModel "qwen3.8-max" "Qwen3.8 Max" (Some 1_000_000)
      simpleModel "qwen3.8-flash" "Qwen3.8 Flash" (Some 1_000_000)
      simpleModel "qwen3-coder-plus" "Qwen3 Coder Plus" (Some 1_000_000) ]

let private miniMaxModels =
    [ simpleModel ChatClientFactory.MiniMaxModel "MiniMax M3" (Some 1_000_000) ]

let private doubaoModels =
    [ simpleModel "doubao-seed-2.0-pro" "Doubao Seed 2.0 Pro" (Some 256_000)
      simpleModel "doubao-seed-2.0-code" "Doubao Seed 2.0 Code" (Some 256_000) ]

let private mimoModels =
    [ simpleModel "mimo-v2.6-pro" "MiMo V2.6 Pro" (Some 1_048_576)
      simpleModel "mimo-v2.6-flash" "MiMo V2.6 Flash" (Some 1_048_576) ]

let private commandCodeModels =
    [ simpleModel "deepseek/deepseek-v4.1-flash" "DeepSeek V4.1 Flash" (Some 1_000_000)
      simpleModel "z-ai/glm-5.3-flash" "GLM-5.3 Flash" (Some 1_048_576)
      simpleModel "Qwen/Qwen3.8-Flash" "Qwen 3.8 Flash" (Some 1_000_000)
      simpleModel "moonshotai/Kimi-K3.1-Pro" "Kimi K3.1 Pro" (Some 1_048_576)
      simpleModel "zai-org/GLM-5.3" "GLM-5.3" (Some 1_000_000) ]

let all : Preset list =
    [ // 模型厂商
      preset "openai" "OpenAI" "OA" "#10A37F" vendorCategory "platform.openai.com" [ "GPT"; "ChatGPT"; "o4" ]
          [ variant "default" "官方接口" "OpenAI" "openai"
                "https://api.openai.com/v1" "https://platform.openai.com" "https://platform.openai.com/api-keys"
                "OpenAI 官方内置直连；支持拉取账号下完整对话模型列表。" [ "OPENAI_API_KEY" ] (Some "openai") openAiModels ]

      preset "deepseek" "DeepSeek" "DS" "#4D6BFE" vendorCategory "platform.deepseek.com" [ "深度求索"; "deepseek-flash" ]
          [ variant "default" "官方接口" "DeepSeek" "deepseek"
                "https://api.deepseek.com" "https://platform.deepseek.com" "https://platform.deepseek.com/api_keys"
                "DeepSeek 官方内置直连，支持余额查询与完整模型列表拉取。" [ "DEEPSEEK_API_KEY" ] (Some "deepseek") deepSeekModels ]

      preset "zhipu" "Zhipu GLM" "GLM" "#2D5CF6" vendorCategory "open.bigmodel.cn" [ "智谱"; "z.ai"; "BigModel"; "glm" ]
          [ variant "cn-payg" "国内按量" "Zhipu GLM" "zhipu"
                "https://open.bigmodel.cn/api/paas/v4" "https://open.bigmodel.cn" "https://open.bigmodel.cn/usercenter/apikeys"
                "智谱开放平台中国区按量计费。" [ "ZHIPU_API_KEY"; "BIGMODEL_API_KEY" ] None zhipuModels
            variant "cn-coding" "国内 Coding Plan" "Zhipu Coding Plan" "zhipu-coding"
                "https://open.bigmodel.cn/api/coding/paas/v4" "https://open.bigmodel.cn" "https://open.bigmodel.cn/usercenter/apikeys"
                "智谱 GLM Coding 编程订阅专属端点。" [ "ZHIPU_API_KEY"; "BIGMODEL_API_KEY" ] None zhipuModels
            variant "intl-payg" "国际按量 (Z.ai)" "Z.ai" "zai"
                "https://api.z.ai/api/paas/v4" "https://z.ai" "https://z.ai/manage-apikey/apikey-list"
                "Z.ai 国际区按量计费。" [ "ZAI_API_KEY" ] None zhipuModels
            variant "intl-coding" "国际 Coding Plan" "Z.ai Coding Plan" "zai-coding"
                "https://api.z.ai/api/coding/paas/v4" "https://z.ai" "https://z.ai/manage-apikey/apikey-list"
                "Z.ai 国际区 Coding 编程订阅专属端点。" [ "ZAI_API_KEY" ] None zhipuModels ]

      preset "kimi" "Kimi" "KM" "#1E293B" vendorCategory "platform.moonshot.cn" [ "月之暗面"; "moonshot"; "kimi-k3" ]
          [ variant "cn" "中国大陆" "Kimi" "kimi"
                "https://api.moonshot.cn/v1" "https://platform.moonshot.cn" "https://platform.moonshot.cn/console/api-keys"
                "Moonshot AI 中国大陆开放平台。" [ "MOONSHOT_API_KEY" ] None kimiModels
            variant "intl" "国际" "Kimi Global" "kimi-global"
                "https://api.moonshot.ai/v1" "https://platform.moonshot.ai" "https://platform.moonshot.ai/console/api-keys"
                "Moonshot AI 国际站。" [ "MOONSHOT_API_KEY" ] None kimiModels
            variant "coding" "Kimi For Coding" "Kimi Coding" "kimi-coding"
                "https://api.kimi.com/coding/v1" "https://www.kimi.com/coding" "https://www.kimi.com/coding"
                "Kimi Coding 订阅专属兼容端点。" [ "KIMI_API_KEY"; "MOONSHOT_API_KEY" ] None kimiModels ]

      preset "qwencloud" "QwenCloud (阿里云百炼)" "QW" "#615CED" vendorCategory "bailian.console.aliyun.com" [ "通义千问"; "百炼"; "dashscope"; "aliyun"; "qwen" ]
          [ variant "cn" "中国大陆" "QwenCloud" "qwencloud"
                "https://dashscope.aliyuncs.com/compatible-mode/v1" "https://bailian.console.aliyun.com" "https://bailian.console.aliyun.com/?apiKey=1#/api-key"
                "阿里云百炼 OpenAI 兼容模式（北京地域）。" [ "DASHSCOPE_API_KEY" ] None qwenModels
            variant "intl" "国际 (新加坡)" "QwenCloud Intl" "qwencloud-intl"
                "https://dashscope-intl.aliyuncs.com/compatible-mode/v1" "https://www.alibabacloud.com/help/en/model-studio" "https://modelstudio.console.alibabacloud.com/?tab=api#/api-key"
                "阿里云百炼国际版 OpenAI 兼容模式。" [ "DASHSCOPE_API_KEY" ] None qwenModels ]

      preset "minimax" "MiniMax" "MM" "#E11D48" vendorCategory "platform.minimaxi.com" [ "稀宇科技"; "海螺"; "minimaxi" ]
          [ variant "cn" "中国大陆" "MiniMax" "minimax"
                "https://api.minimaxi.com/v1" "https://platform.minimaxi.com" "https://platform.minimaxi.com/user-center/basic-information/interface-key"
                "MiniMax 中国大陆开放平台。" [ "MINIMAX_CN_API_KEY"; "MiniMax"; "MINIMAX" ] None miniMaxModels
            variant "intl" "国际" "MiniMax Global" "minimax-intl"
                "https://api.minimax.io/v1" "https://platform.minimax.io" "https://platform.minimax.io/user-center/basic-information/interface-key"
                "MiniMax 国际开放平台。" [ "MINIMAX_API_KEY" ] None miniMaxModels ]

      preset "volcengine" "火山引擎 (豆包 Ark)" "HS" "#2563EB" vendorCategory "volcengine.com" [ "豆包"; "字节"; "ark"; "doubao"; "byteplus" ]
          [ variant "payg" "按量付费" "火山引擎 Ark" "volcengine"
                "https://ark.cn-beijing.volces.com/api/v3" "https://console.volcengine.com/ark" "https://console.volcengine.com/ark/region:ark+cn-beijing/apiKey"
                "火山方舟按量付费端点。" [ "ARK_API_KEY" ] None doubaoModels
            variant "coding" "Coding Plan" "火山引擎 Coding Plan" "volcengine-coding"
                "https://ark.cn-beijing.volces.com/api/coding/v3" "https://console.volcengine.com/ark" "https://console.volcengine.com/ark/region:ark+cn-beijing/apiKey"
                "火山方舟 Coding Plan 编程套餐端点。" [ "ARK_API_KEY" ] None doubaoModels ]

      preset "mimo" "Xiaomi MiMo" "MI" "#FF6900" vendorCategory "platform.xiaomimimo.com" [ "小米"; "xiaomi"; "mimo" ]
          [ variant "default" "官方接口" "Xiaomi MiMo" "mimo"
                "https://api.xiaomimimo.com/v1" "https://platform.xiaomimimo.com" "https://platform.xiaomimimo.com/#/console/api-keys"
                "小米 MiMo 开放平台。" [ "MIMO_API_KEY" ] None mimoModels ]

      preset "stepfun" "StepFun (阶跃星辰)" "SF" "#0EA5E9" vendorCategory "platform.stepfun.com" [ "阶跃星辰"; "step-5" ]
          [ variant "default" "官方接口" "StepFun" "stepfun"
                "https://api.stepfun.com/v1" "https://platform.stepfun.com" "https://platform.stepfun.com/interface-key"
                "阶跃星辰开放平台。" [ "STEPFUN_API_KEY" ] None [ simpleModel "step-5" "Step 5" (Some 1_000_000) ] ]

      preset "xai" "xAI (Grok)" "xA" "#475569" vendorCategory "console.x.ai" [ "grok" ]
          [ variant "default" "官方接口" "xAI" "xai"
                "https://api.x.ai/v1" "https://console.x.ai" "https://console.x.ai"
                "xAI Grok 官方接口。" [ "XAI_API_KEY" ] None [ pm "grok-4.7" "Grok 4.7" (Some 200_000) [ "low"; "medium"; "high"; "xhigh" ] (Some "high") ] ]

      preset "hunyuan" "腾讯云 (Hunyuan)" "HY" "#0052D9" vendorCategory "cloud.tencent.com" [ "腾讯"; "混元"; "tencent"; "hy4"; "hy3" ]
          [ variant "default" "官方接口" "腾讯云混元" "hunyuan"
                "https://api.hunyuan.cloud.tencent.com/v1" "https://cloud.tencent.com/product/hunyuan" "https://console.cloud.tencent.com/hunyuan/api-key"
                "腾讯云混元 OpenAI 兼容接口。" [ "HUNYUAN_API_KEY" ] None
                [ pm "hy4" "Hy4" (Some 1_048_576) [ "none"; "high" ] (Some "none")
                  pm "hy3" "Hy3" (Some 256_000) [ "none"; "low"; "high" ] (Some "none") ] ]

      preset "longcat" "LongCat" "LC" "#16A34A" vendorCategory "longcat.chat" [ "美团"; "meituan" ]
          [ variant "default" "官方接口" "LongCat" "longcat"
                "https://api.longcat.chat/openai/v1" "https://longcat.chat" "https://longcat.chat/platform/api_keys"
                "LongCat OpenAI 兼容接口。" [ "LONGCAT_API_KEY" ] None [ simpleModel "LongCat-Flash-Chat" "LongCat Flash Chat" (Some 1_000_000) ] ]

      // 第三方平台
      preset "opencode" "OpenCode" "OC" "#2E8B6E" thirdPartyCategory "opencode.ai" [ "opencode-go"; "opencode-zen"; "zen"; "go" ]
          [ variant "go" "编程订阅 (Go)" "OpenCode Go" "opencode-go"
                "https://opencode.ai/inference/go/openai/v1" "https://opencode.ai/go" "https://opencode.ai/console"
                "OpenCode Go 是面向编程场景的订阅服务，可点击「获取模型列表」拉取所有可用订阅模型并查询用量。"
                [ "OPENCODE_API_KEY" ] (Some "opencode-go") openCodeGoModels
            variant "zen" "按量付费 (Zen)" "OpenCode Zen" "opencode-zen"
                "https://opencode.ai/zen/v1" "https://opencode.ai/zen" "https://opencode.ai/console"
                "OpenCode Zen 按量付费网关，点击「获取模型列表」可导入最新模型目录。"
                [ "OPENCODE_ZEN_API_KEY"; "OPENCODE_API_KEY" ] None [] ]

      preset "openrouter" "OpenRouter" "OR" "#6366F1" thirdPartyCategory "openrouter.ai" [ "open router" ]
          [ variant "default" "官方接口" "OpenRouter" "openrouter"
                "https://openrouter.ai/api/v1" "https://openrouter.ai" "https://openrouter.ai/settings/keys"
                "支持按账号权限拉取模型与管理密钥余额查询。" [ "OPENROUTER_API_KEY" ] None [] ]

      preset "siliconflow" "SiliconFlow (硅基流动)" "SF" "#6E29F6" thirdPartyCategory "siliconflow.cn" [ "硅基流动"; "silicon" ]
          [ variant "cn" "中国大陆" "SiliconFlow" "siliconflow"
                "https://api.siliconflow.cn/v1" "https://siliconflow.cn" "https://cloud.siliconflow.cn/account/ak"
                "硅基流动中国区接口。" [ "SILICONFLOW_API_KEY" ] None []
            variant "intl" "国际" "SiliconFlow Intl" "siliconflow-intl"
                "https://api.siliconflow.com/v1" "https://siliconflow.com" "https://cloud.siliconflow.com/account/ak"
                "硅基流动国际区接口。" [ "SILICONFLOW_API_KEY" ] None [] ]

      preset "aihubmix" "AiHubMix" "AH" "#006FFB" thirdPartyCategory "aihubmix.com" [ "hubmix" ]
          [ variant "main" "主站" "AiHubMix" "aihubmix"
                "https://aihubmix.com/v1" "https://aihubmix.com" "https://aihubmix.com/token"
                "AiHubMix 聚合网关。" [ "AIHUBMIX_API_KEY" ] None []
            variant "api" "备用域名" "AiHubMix API" "aihubmix-api"
                "https://api.aihubmix.com/v1" "https://aihubmix.com" "https://aihubmix.com/token"
                "AiHubMix 备用 API 域名。" [ "AIHUBMIX_API_KEY" ] None [] ]

      preset "command-code" "Command Code" "CC" "#0F766E" thirdPartyCategory "commandcode.ai" [ "cmd"; "commandcode" ]
          [ variant "default" "官方接口" "Command Code" "command-code"
                "https://api.commandcode.ai/provider/v1" "https://commandcode.ai" "https://commandcode.ai/settings/keys"
                "Command Code 聚合网关。" [ "COMMAND_CODE_API_KEY"; "CMD_API_KEY" ] None commandCodeModels ]

      preset "together" "Together AI" "TG" "#0284C7" thirdPartyCategory "together.ai" [ "togetherai" ]
          [ variant "default" "官方接口" "Together AI" "together"
                "https://api.together.xyz/v1" "https://www.together.ai" "https://api.together.ai/settings/api-keys"
                "Together AI 推理接口。" [ "TOGETHER_API_KEY" ] None [] ]

      preset "fireworks" "Fireworks AI" "FW" "#9333EA" thirdPartyCategory "fireworks.ai" [ "fireworks" ]
          [ variant "default" "官方接口" "Fireworks AI" "fireworks"
                "https://api.fireworks.ai/inference/v1" "https://fireworks.ai" "https://fireworks.ai/account/api-keys"
                "Fireworks AI 推理接口。" [ "FIREWORKS_API_KEY" ] None [] ]

      preset "groq" "Groq" "GQ" "#F97316" thirdPartyCategory "groq.com" [ "lpu" ]
          [ variant "default" "官方接口" "Groq" "groq"
                "https://api.groq.com/openai/v1" "https://console.groq.com" "https://console.groq.com/keys"
                "Groq OpenAI 兼容推理接口。" [ "GROQ_API_KEY" ] None [] ]

      // 云服务商
      preset "github-models" "GitHub Models" "GH" "#334155" cloudCategory "github.com" [ "azure"; "github" ]
          [ variant "default" "推理接口" "GitHub Models" "github-models"
                "https://models.inference.ai.azure.com" "https://github.com/marketplace/models" "https://github.com/settings/tokens"
                "使用 GitHub PAT 访问 GitHub Models 目录。" [ "GITHUB_TOKEN" ] None [] ]

      preset "nvidia" "Nvidia NIM" "NV" "#76B900" cloudCategory "build.nvidia.com" [ "nim"; "英伟达" ]
          [ variant "default" "官方接口" "Nvidia NIM" "nvidia"
                "https://integrate.api.nvidia.com/v1" "https://build.nvidia.com" "https://build.nvidia.com"
                "NVIDIA NIM 推理平台。" [ "NVIDIA_API_KEY" ] None [] ]

      preset "modelscope" "ModelScope (魔搭)" "MS" "#624AFF" cloudCategory "modelscope.cn" [ "魔搭"; "阿里云" ]
          [ variant "default" "推理接口" "ModelScope" "modelscope"
                "https://api-inference.modelscope.cn/v1" "https://modelscope.cn" "https://modelscope.cn/my/myaccesstoken"
                "魔搭社区 OpenAI 兼容 API 推理接口。" [ "MODELSCOPE_API_KEY" ] None [] ]

      // 本地服务
      preset "ollama" "Ollama" "OL" "#475569" localCategory "ollama.com" [ "localhost"; "local" ]
          [ variant "default" "本机" "Ollama" "ollama"
                "http://127.0.0.1:11434/v1" "https://ollama.com" ""
                "本机回环服务无需填写密钥；启动 Ollama 后直接点击「获取模型列表」。" [] None [] ]

      preset "lm-studio" "LM Studio" "LM" "#4338CA" localCategory "lmstudio.ai" [ "lmstudio"; "localhost"; "local" ]
          [ variant "default" "本机" "LM Studio" "lm-studio"
                "http://127.0.0.1:1234/v1" "https://lmstudio.ai" ""
                "本机回环服务无需填写密钥；在 LM Studio 加载模型后可自动拉取。" [] None [] ]

      preset "vllm" "vLLM" "vL" "#0F766E" localCategory "docs.vllm.ai" [ "localhost"; "local" ]
          [ variant "default" "本机" "vLLM" "vllm"
                "http://127.0.0.1:8000/v1" "https://docs.vllm.ai" ""
                "连接本机 vLLM OpenAI 兼容服务。" [] None [] ]

      preset "llama-cpp" "llama.cpp" "LC" "#64748B" localCategory "github.com/ggml-org" [ "llamacpp"; "localhost"; "local" ]
          [ variant "default" "本机" "llama.cpp" "llama-cpp"
                "http://127.0.0.1:8080/v1" "https://github.com/ggml-org/llama.cpp" ""
                "连接本机 llama-server OpenAI 兼容服务。" [] None [] ] ]

let customPreset : Preset =
    preset "custom" "自定义配置" "CU" "#475569" "自定义" "" [ "OpenAI-compatible"; "兼容接口" ]
        [ variant "default" "自定义" "" "" "" "" ""
              "手动填写 OpenAI 兼容 API 请求地址、密钥与模型列表。" [] None [] ]

let toProviderModel (model: PresetModel) : ProviderModel =
    let hasThinking = not model.ThinkingLevels.IsEmpty || model.DefaultThinking.IsSome
    if model.ContextWindow.IsNone && not hasThinking then
        ProviderModel(model.Id, model.Name)
    else
        let levels = if model.ThinkingLevels.IsEmpty then null else List.toArray model.ThinkingLevels
        let defaultLevel = model.DefaultThinking |> Option.toObj
        let ctx = Option.toNullable model.ContextWindow
        let windows =
            model.ContextWindow
            |> Option.map (fun tokens -> [| ContextWindowOption(tokens, ModelCapabilityRegistry.FormatTokens tokens) |])
            |> Option.toObj
        let caps = ModelCapabilityOverrides(ThinkingLevels = levels, DefaultThinkingLevel = defaultLevel, DefaultContextWindowTokens = ctx, ContextWindows = windows)
        ProviderModel(model.Id, model.Name, caps)

let findByPilotId (pilotId: string) : (Preset * Variant) option =
    all
    |> List.tryPick (fun p ->
        p.Variants
        |> List.tryFind (fun v -> v.PilotId = Some pilotId)
        |> Option.map (fun v -> p, v))

let suggestProviderId (rawName: string | null) (occupiedIds: ISet<string>) : string =
    let text = match rawName with Null -> "" | NonNull s -> s.Trim().ToLowerInvariant()
    let sb = StringBuilder()
    let mutable prevDash = true
    for ch in text do
        if (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') then
            sb.Append ch |> ignore
            prevDash <- false
        elif (ch = '-' || ch = '_' || ch = '.') && not prevDash then
            sb.Append ch |> ignore
            prevDash <- false
        elif not prevDash then
            sb.Append '-' |> ignore
            prevDash <- true
    let mutable slug = sb.ToString().Trim('-', '_', '.')
    if slug.Length > 56 then slug <- slug.Substring(0, 56).Trim('-', '_', '.')
    if slug = "" || not ((slug[0] >= 'a' && slug[0] <= 'z') || (slug[0] >= '0' && slug[0] <= '9')) then
        slug <- "custom"
    if not (occupiedIds.Contains slug) then slug
    else
        Seq.initInfinite (fun index -> sprintf "%s-%d" slug (index + 2))
        |> Seq.find (occupiedIds.Contains >> not)

let private matchesTerms (terms: string array) (preset: Preset) =
    if terms.Length = 0 then true
    else
        let fields =
            [ preset.Id; preset.Name; preset.Category; preset.Domain ]
            @ preset.Aliases
            @ (preset.Variants |> List.collect (fun v -> [ v.Label; v.ProviderName; v.SuggestedId; v.BaseUrl; v.Website ]))
        terms
        |> Array.forall (fun term ->
            fields |> List.exists (fun field -> not (String.IsNullOrEmpty field) && field.Contains(term, StringComparison.OrdinalIgnoreCase)))

let search (query: string | null) (category: string option) : Preset list =
    let terms =
        match query with
        | Null -> [||]
        | NonNull text -> text.Split([| ' '; '\t'; '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)

    all
    |> List.filter (fun p ->
        let matchesCategory = category |> Option.forall ((=) p.Category)
        matchesCategory && matchesTerms terms p)

let countByCategory (query: string | null) : (string * int) list =
    let matching = search query None
    categories
    |> List.map (fun cat -> cat, matching |> List.filter (fun p -> p.Category = cat) |> List.length)
