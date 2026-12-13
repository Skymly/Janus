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

let private preset id name badgeText category domain aliases variants : Preset =
    { Id = id
      Name = name
      BadgeText = badgeText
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

let private anthropicModels =
    [ pm "claude-sonnet-4-6" "Claude Sonnet 4.6" (Some 200_000) [ "off"; "low"; "medium"; "high"; "max" ] (Some "medium")
      pm "claude-opus-4-6" "Claude Opus 4.6" (Some 200_000) [ "off"; "low"; "medium"; "high"; "max" ] (Some "medium")
      pm "claude-haiku-4-5" "Claude Haiku 4.5" (Some 200_000) [ "off"; "low"; "medium"; "high" ] None ]

let private geminiModels =
    [ pm "gemini-2.5-pro" "Gemini 2.5 Pro" (Some 1_000_000) [ "off"; "low"; "medium"; "high" ] (Some "medium")
      pm "gemini-2.5-flash" "Gemini 2.5 Flash" (Some 1_000_000) [ "off"; "low"; "medium"; "high" ] (Some "medium")
      pm "gemini-3.1-pro-preview" "Gemini 3.1 Pro Preview" (Some 1_000_000) [ "off"; "low"; "medium"; "high" ] (Some "medium")
      pm "gemini-3-flash-preview" "Gemini 3 Flash Preview" (Some 1_000_000) [ "off"; "low"; "medium"; "high" ] (Some "medium") ]

let private mistralModels =
    [ simpleModel "mistral-large-latest" "Mistral Large" (Some 128_000)
      simpleModel "devstral-latest" "Devstral" (Some 256_000)
      simpleModel "codestral-latest" "Codestral" (Some 256_000)
      pm "magistral-medium-latest" "Magistral Medium" (Some 128_000) [ "low"; "medium"; "high" ] None ]

let private cohereModels =
    [ simpleModel "command-a-03-2025" "Command A" (Some 256_000)
      simpleModel "command-r-plus" "Command R+" (Some 128_000) ]

let private perplexityModels =
    [ simpleModel "sonar-pro" "Sonar Pro" (Some 200_000)
      pm "sonar-reasoning-pro" "Sonar Reasoning Pro" (Some 128_000) [ "low"; "medium"; "high" ] None
      simpleModel "sonar" "Sonar" (Some 128_000) ]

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
      preset "openai" "OpenAI" "OA" vendorCategory "platform.openai.com" [ "GPT"; "ChatGPT"; "o4" ]
          [ variant "default" "官方接口" "OpenAI" "openai"
                "https://api.openai.com/v1" "https://platform.openai.com" "https://platform.openai.com/api-keys"
                "OpenAI 官方内置直连；支持拉取账号下完整对话模型列表。" [ "OPENAI_API_KEY" ] (Some "openai") openAiModels ]

      preset "anthropic" "Anthropic (Claude)" "CL" vendorCategory "console.anthropic.com" [ "claude"; "sonnet"; "opus"; "haiku" ]
          [ variant "default" "OpenAI 兼容接口" "Anthropic" "anthropic"
                "https://api.anthropic.com/v1" "https://www.anthropic.com" "https://console.anthropic.com/settings/keys"
                "Anthropic 官方 OpenAI 兼容层；支持拉取账号下 Claude 模型列表，可在高级选项附加 anthropic-workspace-id 等请求头。"
                [ "ANTHROPIC_API_KEY" ] None anthropicModels ]

      preset "google" "Google Gemini" "GM" vendorCategory "aistudio.google.com" [ "gemini"; "google ai"; "ai studio"; "谷歌" ]
          [ variant "default" "Google AI Studio" "Google Gemini" "google"
                "https://generativelanguage.googleapis.com/v1beta/openai" "https://ai.google.dev" "https://aistudio.google.com/apikey"
                "Google Gemini 官方 OpenAI 兼容端点；支持直接拉取并自动规范化模型 ID。"
                [ "GEMINI_API_KEY"; "GOOGLE_GENERATIVE_AI_API_KEY" ] None geminiModels ]

      preset "deepseek" "DeepSeek" "DS" vendorCategory "platform.deepseek.com" [ "深度求索"; "deepseek-flash" ]
          [ variant "default" "官方接口" "DeepSeek" "deepseek"
                "https://api.deepseek.com" "https://platform.deepseek.com" "https://platform.deepseek.com/api_keys"
                "DeepSeek 官方内置直连，支持余额查询与完整模型列表拉取。" [ "DEEPSEEK_API_KEY" ] (Some "deepseek") deepSeekModels ]

      preset "xai" "xAI (Grok)" "xA" vendorCategory "console.x.ai" [ "grok" ]
          [ variant "default" "官方接口" "xAI" "xai"
                "https://api.x.ai/v1" "https://console.x.ai" "https://console.x.ai"
                "xAI Grok 官方接口。" [ "XAI_API_KEY" ] None [ pm "grok-4.7" "Grok 4.7" (Some 200_000) [ "low"; "medium"; "high"; "xhigh" ] (Some "high") ] ]

      preset "mistral" "Mistral AI" "MT" vendorCategory "console.mistral.ai" [ "codestral"; "devstral"; "magistral"; "ministral" ]
          [ variant "default" "官方接口" "Mistral AI" "mistral"
                "https://api.mistral.ai/v1" "https://mistral.ai" "https://console.mistral.ai/api-keys"
                "Mistral AI 官方 OpenAI 兼容接口，支持 Mistral、Devstral 与 Codestral 模型。" [ "MISTRAL_API_KEY" ] None mistralModels
            variant "codestral" "Codestral 专属" "Mistral Codestral" "codestral"
                "https://codestral.mistral.ai/v1" "https://mistral.ai" "https://console.mistral.ai/codestral"
                "Mistral Codestral 独立代码模型端点。" [ "CODESTRAL_API_KEY"; "MISTRAL_API_KEY" ] None
                [ simpleModel "codestral-latest" "Codestral" (Some 256_000) ] ]

      preset "cohere" "Cohere" "CO" vendorCategory "dashboard.cohere.com" [ "command"; "command-a"; "command-r" ]
          [ variant "default" "OpenAI 兼容接口" "Cohere" "cohere"
                "https://api.cohere.ai/compatibility/v1" "https://cohere.com" "https://dashboard.cohere.com/api-keys"
                "Cohere OpenAI 兼容 API，适用于 Command A / Command R 系列模型。" [ "COHERE_API_KEY" ] None cohereModels ]

      preset "perplexity" "Perplexity" "PX" vendorCategory "perplexity.ai" [ "sonar"; "pplx"; "联网搜索" ]
          [ variant "default" "官方接口" "Perplexity" "perplexity"
                "https://api.perplexity.ai" "https://www.perplexity.ai" "https://www.perplexity.ai/settings/api"
                "Perplexity Sonar 联网搜索增强模型接口。" [ "PERPLEXITY_API_KEY" ] None perplexityModels ]

      preset "zhipu" "Zhipu GLM" "GLM" vendorCategory "open.bigmodel.cn" [ "智谱"; "z.ai"; "BigModel"; "glm" ]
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

      preset "kimi" "Kimi" "KM" vendorCategory "platform.moonshot.cn" [ "月之暗面"; "moonshot"; "kimi-k3" ]
          [ variant "cn" "中国大陆" "Kimi" "kimi"
                "https://api.moonshot.cn/v1" "https://platform.moonshot.cn" "https://platform.moonshot.cn/console/api-keys"
                "Moonshot AI 中国大陆开放平台。" [ "MOONSHOT_API_KEY" ] None kimiModels
            variant "intl" "国际" "Kimi Global" "kimi-global"
                "https://api.moonshot.ai/v1" "https://platform.moonshot.ai" "https://platform.moonshot.ai/console/api-keys"
                "Moonshot AI 国际站。" [ "MOONSHOT_API_KEY" ] None kimiModels
            variant "coding" "Kimi For Coding" "Kimi Coding" "kimi-coding"
                "https://api.kimi.com/coding/v1" "https://www.kimi.com/coding" "https://www.kimi.com/coding"
                "Kimi Coding 订阅专属兼容端点。" [ "KIMI_API_KEY"; "MOONSHOT_API_KEY" ] None kimiModels ]

      preset "qwencloud" "QwenCloud (阿里云百炼)" "QW" vendorCategory "bailian.console.aliyun.com" [ "通义千问"; "百炼"; "dashscope"; "aliyun"; "qwen"; "bailian" ]
          [ variant "cn" "中国大陆" "QwenCloud" "qwencloud"
                "https://dashscope.aliyuncs.com/compatible-mode/v1" "https://bailian.console.aliyun.com" "https://bailian.console.aliyun.com/?apiKey=1#/api-key"
                "阿里云百炼 OpenAI 兼容模式（北京地域）。" [ "DASHSCOPE_API_KEY" ] None qwenModels
            variant "cn-coding" "国内 Coding Plan" "阿里云百炼 Coding Plan" "qwencloud-coding"
                "https://coding.dashscope.aliyuncs.com/v1" "https://bailian.console.aliyun.com" "https://bailian.console.aliyun.com/?apiKey=1#/api-key"
                "阿里云百炼 Coding Plan 编程套餐专属端点（需使用 sk-sp- 套餐密钥）。" [ "DASHSCOPE_API_KEY" ] None qwenModels
            variant "intl" "国际 (新加坡)" "QwenCloud Intl" "qwencloud-intl"
                "https://dashscope-intl.aliyuncs.com/compatible-mode/v1" "https://www.alibabacloud.com/help/en/model-studio" "https://modelstudio.console.alibabacloud.com/?tab=api#/api-key"
                "阿里云百炼国际版 OpenAI 兼容模式。" [ "DASHSCOPE_API_KEY" ] None qwenModels
            variant "intl-coding" "国际 Coding Plan" "Model Studio Coding Plan" "qwencloud-intl-coding"
                "https://coding-intl.dashscope.aliyuncs.com/v1" "https://www.alibabacloud.com/help/en/model-studio" "https://modelstudio.console.alibabacloud.com/?tab=api#/api-key"
                "阿里云 Model Studio 国际区 Coding Plan 编程套餐端点。" [ "DASHSCOPE_API_KEY" ] None qwenModels ]

      preset "minimax" "MiniMax" "MM" vendorCategory "platform.minimaxi.com" [ "稀宇科技"; "海螺"; "minimaxi" ]
          [ variant "cn" "中国大陆" "MiniMax" "minimax"
                "https://api.minimaxi.com/v1" "https://platform.minimaxi.com" "https://platform.minimaxi.com/user-center/basic-information/interface-key"
                "MiniMax 中国大陆开放平台。" [ "MINIMAX_CN_API_KEY"; "MiniMax"; "MINIMAX" ] None miniMaxModels
            variant "intl" "国际" "MiniMax Global" "minimax-intl"
                "https://api.minimax.io/v1" "https://platform.minimax.io" "https://platform.minimax.io/user-center/basic-information/interface-key"
                "MiniMax 国际开放平台。" [ "MINIMAX_API_KEY" ] None miniMaxModels ]

      preset "volcengine" "火山引擎 (豆包 Ark)" "HS" vendorCategory "volcengine.com" [ "豆包"; "字节"; "ark"; "doubao"; "byteplus"; "modelark" ]
          [ variant "payg" "按量付费" "火山引擎 Ark" "volcengine"
                "https://ark.cn-beijing.volces.com/api/v3" "https://console.volcengine.com/ark" "https://console.volcengine.com/ark/region:ark+cn-beijing/apiKey"
                "火山方舟按量付费端点。" [ "ARK_API_KEY" ] None doubaoModels
            variant "coding" "Coding Plan" "火山引擎 Coding Plan" "volcengine-coding"
                "https://ark.cn-beijing.volces.com/api/coding/v3" "https://console.volcengine.com/ark" "https://console.volcengine.com/ark/region:ark+cn-beijing/apiKey"
                "火山方舟 Coding Plan 编程套餐端点。" [ "ARK_API_KEY" ] None doubaoModels
            variant "byteplus" "国际版 (BytePlus)" "BytePlus ModelArk" "byteplus"
                "https://ark.ap-southeast.bytepluses.com/api/v3" "https://console.byteplus.com/ark" "https://console.byteplus.com/ark/region:ark+ap-southeast-1/apiKey"
                "BytePlus ModelArk 国际版端点。" [ "BYTEPLUS_API_KEY"; "ARK_API_KEY" ] None doubaoModels ]

      preset "qianfan" "百度千帆 (Qianfan)" "QF" vendorCategory "console.bce.baidu.com" [ "baidu"; "百度"; "文心"; "ernie" ]
          [ variant "default" "官方接口" "百度千帆" "qianfan"
                "https://qianfan.baidubce.com/v2" "https://cloud.baidu.com/product-s/qianfan_home" "https://console.bce.baidu.com/iam/#/iam/apikey/list"
                "百度智能云千帆 ModelBuilder v2 OpenAI 兼容接口，点击「获取模型列表」导入模型。" [ "QIANFAN_API_KEY"; "BAIDU_API_KEY" ] None [] ]

      preset "mimo" "Xiaomi MiMo" "MI" vendorCategory "platform.xiaomimimo.com" [ "小米"; "xiaomi"; "mimo" ]
          [ variant "default" "官方接口" "Xiaomi MiMo" "mimo"
                "https://api.xiaomimimo.com/v1" "https://platform.xiaomimimo.com" "https://platform.xiaomimimo.com/#/console/api-keys"
                "小米 MiMo 开放平台。" [ "MIMO_API_KEY" ] None mimoModels ]

      preset "stepfun" "StepFun (阶跃星辰)" "SF" vendorCategory "platform.stepfun.com" [ "阶跃星辰"; "step-5" ]
          [ variant "default" "官方接口" "StepFun" "stepfun"
                "https://api.stepfun.com/v1" "https://platform.stepfun.com" "https://platform.stepfun.com/interface-key"
                "阶跃星辰开放平台。" [ "STEPFUN_API_KEY" ] None [ simpleModel "step-5" "Step 5" (Some 1_000_000) ] ]

      preset "hunyuan" "腾讯云 (Hunyuan)" "HY" vendorCategory "cloud.tencent.com" [ "腾讯"; "混元"; "tencent"; "hy4"; "hy3" ]
          [ variant "default" "官方接口" "腾讯云混元" "hunyuan"
                "https://api.hunyuan.cloud.tencent.com/v1" "https://cloud.tencent.com/product/hunyuan" "https://console.cloud.tencent.com/hunyuan/api-key"
                "腾讯云混元 OpenAI 兼容接口。" [ "HUNYUAN_API_KEY" ] None
                [ pm "hy4" "Hy4" (Some 1_048_576) [ "none"; "high" ] (Some "none")
                  pm "hy3" "Hy3" (Some 256_000) [ "none"; "low"; "high" ] (Some "none") ] ]

      preset "longcat" "LongCat" "LC" vendorCategory "longcat.chat" [ "美团"; "meituan" ]
          [ variant "default" "官方接口" "LongCat" "longcat"
                "https://api.longcat.chat/openai/v1" "https://longcat.chat" "https://longcat.chat/platform/api_keys"
                "LongCat OpenAI 兼容接口。" [ "LONGCAT_API_KEY" ] None [ simpleModel "LongCat-Flash-Chat" "LongCat Flash Chat" (Some 1_000_000) ] ]

      // 第三方平台
      preset "opencode" "OpenCode" "OC" thirdPartyCategory "opencode.ai" [ "opencode-go"; "opencode-zen"; "zen"; "go" ]
          [ variant "go" "编程订阅 (Go)" "OpenCode Go" "opencode-go"
                "https://opencode.ai/inference/go/openai/v1" "https://opencode.ai/go" "https://opencode.ai/console"
                "OpenCode Go 是面向编程场景的订阅服务，可点击「获取模型列表」拉取所有可用订阅模型并查询用量。"
                [ "OPENCODE_API_KEY" ] (Some "opencode-go") openCodeGoModels
            variant "zen" "按量付费 (Zen)" "OpenCode Zen" "opencode-zen"
                "https://opencode.ai/zen/v1" "https://opencode.ai/zen" "https://opencode.ai/console"
                "OpenCode Zen 按量付费网关，点击「获取模型列表」可导入最新模型目录。"
                [ "OPENCODE_ZEN_API_KEY"; "OPENCODE_API_KEY" ] None [] ]

      preset "openrouter" "OpenRouter" "OR" thirdPartyCategory "openrouter.ai" [ "open router" ]
          [ variant "default" "全球主站" "OpenRouter" "openrouter"
                "https://openrouter.ai/api/v1" "https://openrouter.ai" "https://openrouter.ai/settings/keys"
                "支持按账号权限拉取模型与管理密钥余额查询；可在高级选项附加 HTTP-Referer / X-Title 请求头。" [ "OPENROUTER_API_KEY" ] None []
            variant "eu" "欧洲区域 (EU)" "OpenRouter EU" "openrouter-eu"
                "https://eu.openrouter.ai/api/v1" "https://openrouter.ai" "https://openrouter.ai/settings/keys"
                "OpenRouter 欧洲区域端点，满足欧盟数据驻留需求。" [ "OPENROUTER_API_KEY" ] None [] ]

      preset "vercel" "Vercel AI Gateway" "VC" thirdPartyCategory "vercel.com" [ "ai-gateway"; "vercel-ai" ]
          [ variant "default" "官方网关" "Vercel AI Gateway" "vercel"
                "https://ai-gateway.vercel.sh/v1" "https://vercel.com/ai-gateway" "https://vercel.com/~/ai/api-keys"
                "Vercel 统一多模型路由网关，点击「获取模型列表」导入可用模型。" [ "AI_GATEWAY_API_KEY" ] None [] ]

      preset "groq" "Groq" "GQ" thirdPartyCategory "groq.com" [ "lpu" ]
          [ variant "default" "官方接口" "Groq" "groq"
                "https://api.groq.com/openai/v1" "https://console.groq.com" "https://console.groq.com/keys"
                "Groq OpenAI 兼容推理接口。" [ "GROQ_API_KEY" ] None [] ]

      preset "cerebras" "Cerebras" "CB" thirdPartyCategory "cloud.cerebras.ai" [ "wafer"; "fast" ]
          [ variant "default" "官方接口" "Cerebras" "cerebras"
                "https://api.cerebras.ai/v1" "https://cloud.cerebras.ai" "https://cloud.cerebras.ai/platform"
                "Cerebras 超高速推理服务，支持 OpenAI 兼容接口与模型列表拉取。" [ "CEREBRAS_API_KEY" ] None [] ]

      preset "together" "Together AI" "TG" thirdPartyCategory "together.ai" [ "togetherai" ]
          [ variant "default" "官方接口" "Together AI" "together"
                "https://api.together.xyz/v1" "https://www.together.ai" "https://api.together.ai/settings/api-keys"
                "Together AI 推理接口。" [ "TOGETHER_API_KEY" ] None [] ]

      preset "fireworks" "Fireworks AI" "FW" thirdPartyCategory "fireworks.ai" [ "fireworks" ]
          [ variant "default" "官方接口" "Fireworks AI" "fireworks"
                "https://api.fireworks.ai/inference/v1" "https://fireworks.ai" "https://fireworks.ai/account/api-keys"
                "Fireworks AI 推理接口。" [ "FIREWORKS_API_KEY" ] None [] ]

      preset "deepinfra" "DeepInfra" "DI" thirdPartyCategory "deepinfra.com" [ "deep infra" ]
          [ variant "default" "官方接口" "DeepInfra" "deepinfra"
                "https://api.deepinfra.com/v1/openai" "https://deepinfra.com" "https://deepinfra.com/dash/api_keys"
                "DeepInfra Serverless 开源模型推理接口。" [ "DEEPINFRA_API_KEY" ] None [] ]

      preset "huggingface" "Hugging Face" "HF" thirdPartyCategory "huggingface.co" [ "hf"; "inference providers"; "抱脸" ]
          [ variant "default" "Inference Router" "Hugging Face" "huggingface"
                "https://router.huggingface.co/v1" "https://huggingface.co" "https://huggingface.co/settings/tokens"
                "Hugging Face Inference Providers 统一路由网关，使用 HF Token 访问多平台开源模型。"
                [ "HF_TOKEN"; "HUGGINGFACE_API_KEY" ] None [] ]

      preset "siliconflow" "SiliconFlow (硅基流动)" "SF" thirdPartyCategory "siliconflow.cn" [ "硅基流动"; "silicon" ]
          [ variant "cn" "中国大陆" "SiliconFlow" "siliconflow"
                "https://api.siliconflow.cn/v1" "https://siliconflow.cn" "https://cloud.siliconflow.cn/account/ak"
                "硅基流动中国区接口。" [ "SILICONFLOW_API_KEY" ] None []
            variant "intl" "国际" "SiliconFlow Intl" "siliconflow-intl"
                "https://api.siliconflow.com/v1" "https://siliconflow.com" "https://cloud.siliconflow.com/account/ak"
                "硅基流动国际区接口。" [ "SILICONFLOW_API_KEY" ] None [] ]

      preset "aihubmix" "AiHubMix" "AH" thirdPartyCategory "aihubmix.com" [ "hubmix" ]
          [ variant "main" "主站" "AiHubMix" "aihubmix"
                "https://aihubmix.com/v1" "https://aihubmix.com" "https://aihubmix.com/token"
                "AiHubMix 聚合网关。" [ "AIHUBMIX_API_KEY" ] None []
            variant "api" "备用域名" "AiHubMix API" "aihubmix-api"
                "https://api.aihubmix.com/v1" "https://aihubmix.com" "https://aihubmix.com/token"
                "AiHubMix 备用 API 域名。" [ "AIHUBMIX_API_KEY" ] None [] ]

      preset "command-code" "Command Code" "CC" thirdPartyCategory "commandcode.ai" [ "cmd"; "commandcode" ]
          [ variant "default" "官方接口" "Command Code" "command-code"
                "https://api.commandcode.ai/provider/v1" "https://commandcode.ai" "https://commandcode.ai/settings/keys"
                "Command Code 聚合网关。" [ "COMMAND_CODE_API_KEY"; "CMD_API_KEY" ] None commandCodeModels ]

      preset "nebius" "Nebius AI Studio" "NB" thirdPartyCategory "studio.nebius.com" [ "token factory"; "nebius" ]
          [ variant "default" "官方接口" "Nebius AI Studio" "nebius"
                "https://api.studio.nebius.com/v1" "https://studio.nebius.com" "https://studio.nebius.com/settings/api-keys"
                "Nebius Token Factory / AI Studio OpenAI 兼容推理接口。" [ "NEBIUS_API_KEY" ] None [] ]

      preset "novita" "Novita AI" "NT" thirdPartyCategory "novita.ai" [ "novitaai" ]
          [ variant "default" "官方接口" "Novita AI" "novita"
                "https://api.novita.ai/v3/openai" "https://novita.ai" "https://novita.ai/settings/key-management"
                "Novita AI Serverless 开源模型推理接口。" [ "NOVITA_API_KEY" ] None [] ]

      preset "baseten" "Baseten" "BT" thirdPartyCategory "baseten.co" [ "model apis" ]
          [ variant "default" "Model APIs" "Baseten" "baseten"
                "https://inference.baseten.co/v1" "https://www.baseten.co" "https://app.baseten.co/settings/api_keys"
                "Baseten 高性能推理端点。" [ "BASETEN_API_KEY" ] None [] ]

      preset "chutes" "Chutes" "CH" thirdPartyCategory "chutes.ai" [ "bittensor"; "tee" ]
          [ variant "default" "官方接口" "Chutes" "chutes"
                "https://llm.chutes.ai/v1" "https://chutes.ai" "https://chutes.ai/app/api"
                "Chutes Serverless 开源模型推理平台。" [ "CHUTES_API_KEY" ] None [] ]

      preset "venice" "Venice AI" "VN" thirdPartyCategory "venice.ai" [ "privacy"; "zero-retention" ]
          [ variant "default" "官方接口" "Venice AI" "venice"
                "https://api.venice.ai/api/v1" "https://venice.ai" "https://venice.ai/settings/api"
                "Venice AI 隐私优先零留存推理接口。" [ "VENICE_API_KEY" ] None [] ]

      preset "sambanova" "SambaNova" "SN" thirdPartyCategory "cloud.sambanova.ai" [ "rdu" ]
          [ variant "default" "官方接口" "SambaNova" "sambanova"
                "https://api.sambanova.ai/v1" "https://cloud.sambanova.ai" "https://cloud.sambanova.ai/apis"
                "SambaNova Cloud RDU 高速推理接口。" [ "SAMBANOVA_API_KEY" ] None [] ]

      preset "hyperbolic" "Hyperbolic" "HB" thirdPartyCategory "hyperbolic.xyz" [ "hyperbolic labs" ]
          [ variant "default" "官方接口" "Hyperbolic" "hyperbolic"
                "https://api.hyperbolic.xyz/v1" "https://app.hyperbolic.xyz" "https://app.hyperbolic.xyz/settings"
                "Hyperbolic 开源大模型推理接口。" [ "HYPERBOLIC_API_KEY" ] None [] ]

      preset "302ai" "302.AI" "30" thirdPartyCategory "302.ai" [ "302"; "302ai" ]
          [ variant "default" "官方接口" "302.AI" "302ai"
                "https://api.302.ai/v1" "https://302.ai" "https://dash.302.ai/apis/list"
                "302.AI 按量付费多模型聚合接口。" [ "AI302_API_KEY"; "API_302_KEY" ] None [] ]

      preset "zenmux" "ZenMux" "ZM" thirdPartyCategory "zenmux.ai" [ "mux" ]
          [ variant "default" "官方接口" "ZenMux" "zenmux"
                "https://zenmux.ai/api/v1" "https://zenmux.ai" "https://zenmux.ai/platform/apikey"
                "ZenMux 统一多模型路由网关。" [ "ZENMUX_API_KEY" ] None [] ]

      preset "requesty" "Requesty" "RQ" thirdPartyCategory "requesty.ai" [ "router" ]
          [ variant "default" "官方路由" "Requesty" "requesty"
                "https://router.requesty.ai/v1" "https://www.requesty.ai" "https://app.requesty.ai/api-keys"
                "Requesty 多模型路由与容灾网关。" [ "REQUESTY_API_KEY" ] None [] ]

      preset "helicone" "Helicone AI Gateway" "HL" thirdPartyCategory "helicone.ai" [ "gateway"; "observability" ]
          [ variant "default" "AI Gateway" "Helicone" "helicone"
                "https://ai-gateway.helicone.ai/v1" "https://www.helicone.ai" "https://us.helicone.ai/settings/api-keys"
                "Helicone 统一网关与可观测性代理，可在高级选项附加 Helicone 自定义请求头。" [ "HELICONE_API_KEY" ] None [] ]

      preset "friendli" "FriendliAI" "FL" thirdPartyCategory "friendli.ai" [ "friendli serverless" ]
          [ variant "default" "Serverless" "FriendliAI" "friendli"
                "https://api.friendli.ai/serverless/v1" "https://friendli.ai" "https://suite.friendli.ai/user-settings/tokens"
                "FriendliAI Serverless 高吞吐开源模型推理接口。" [ "FRIENDLI_TOKEN" ] None [] ]

      preset "ppio" "PPIO (派欧云)" "PP" thirdPartyCategory "ppinfra.com" [ "派欧云"; "ppinfra" ]
          [ variant "default" "官方接口" "PPIO 派欧云" "ppio"
                "https://api.ppinfra.com/v3/openai" "https://ppinfra.com" "https://ppinfra.com/settings/key-management"
                "PPIO 派欧云 OpenAI 兼容模型推理接口。" [ "PPIO_API_KEY" ] None [] ]

      preset "infini-ai" "无问芯穹 (Infini-AI)" "IF" thirdPartyCategory "cloud.infini-ai.com" [ "无问芯穹"; "infinigence"; "genstudio" ]
          [ variant "default" "GenStudio MaaS" "无问芯穹 Infini-AI" "infini-ai"
                "https://cloud.infini-ai.com/maas/v1" "https://cloud.infini-ai.com" "https://cloud.infini-ai.com/iam/secret/key"
                "无问芯穹 GenStudio OpenAI 兼容 MaaS 接口。" [ "INFINI_API_KEY" ] None [] ]

      // 云服务商
      preset "azure" "Azure OpenAI / Foundry" "AZ" cloudCategory "ai.azure.com" [ "microsoft"; "azure openai"; "foundry"; "微软" ]
          [ variant "openai" "Azure OpenAI v1" "Azure OpenAI" "azure-openai"
                "https://<resource>.openai.azure.com/openai/v1" "https://oai.azure.com" "https://portal.azure.com"
                "请将地址中的 <resource> 替换为你的 Azure OpenAI 资源名；v1 接口原生支持 Bearer 认证，也可在高级选项附加 api-key 请求头。"
                [ "AZURE_OPENAI_API_KEY"; "AZURE_API_KEY" ] None []
            variant "foundry" "Microsoft Foundry" "Azure Foundry" "azure-foundry"
                "https://<resource>.services.ai.azure.com/openai/v1" "https://ai.azure.com" "https://ai.azure.com"
                "请将地址中的 <resource> 替换为你的 Microsoft Foundry 资源名，支持 Foundry 目录下的多厂商模型。"
                [ "AZURE_API_KEY"; "AZURE_OPENAI_API_KEY" ] None [] ]

      preset "cloudflare" "Cloudflare AI" "CF" cloudCategory "dash.cloudflare.com" [ "workers ai"; "ai gateway"; "cf" ]
          [ variant "workers-ai" "Workers AI" "Cloudflare Workers AI" "cloudflare-workers-ai"
                "https://api.cloudflare.com/client/v4/accounts/<account_id>/ai/v1" "https://developers.cloudflare.com/workers-ai" "https://dash.cloudflare.com/profile/api-tokens"
                "请将地址中的 <account_id> 替换为你的 Cloudflare Account ID。" [ "CLOUDFLARE_API_TOKEN" ] None []
            variant "ai-gateway" "AI Gateway" "Cloudflare AI Gateway" "cloudflare-ai-gateway"
                "https://gateway.ai.cloudflare.com/v1/<account_id>/<gateway>/compat" "https://developers.cloudflare.com/ai-gateway" "https://dash.cloudflare.com/profile/api-tokens"
                "请将地址中的 <account_id> 与 <gateway> 替换为你的网关配置；如需网关鉴权，可在高级选项附加 cf-aig-authorization 请求头。"
                [ "CLOUDFLARE_API_TOKEN" ] None [] ]

      preset "google-vertex" "Google Vertex AI" "VX" cloudCategory "cloud.google.com" [ "vertex"; "gcp"; "google cloud" ]
          [ variant "default" "OpenAI 兼容端点" "Google Vertex AI" "google-vertex"
                "https://aiplatform.googleapis.com/v1/projects/<project>/locations/global/endpoints/openapi" "https://cloud.google.com/vertex-ai" "https://console.cloud.google.com/vertex-ai"
                "请将地址中的 <project> 替换为你的 GCP 项目 ID（如需区域端点请替换为对应 region 域名与路径），使用 OAuth 令牌或兼容密钥认证。"
                [ "GOOGLE_VERTEX_API_KEY" ] None [] ]

      preset "github-models" "GitHub Models" "GH" cloudCategory "github.com" [ "azure"; "github" ]
          [ variant "default" "推理接口" "GitHub Models" "github-models"
                "https://models.inference.ai.azure.com" "https://github.com/marketplace/models" "https://github.com/settings/tokens"
                "使用 GitHub PAT 访问 GitHub Models 目录。" [ "GITHUB_TOKEN" ] None [] ]

      preset "nvidia" "Nvidia NIM" "NV" cloudCategory "build.nvidia.com" [ "nim"; "英伟达" ]
          [ variant "default" "官方接口" "Nvidia NIM" "nvidia"
                "https://integrate.api.nvidia.com/v1" "https://build.nvidia.com" "https://build.nvidia.com"
                "NVIDIA NIM 推理平台。" [ "NVIDIA_API_KEY" ] None [] ]

      preset "scaleway" "Scaleway" "SC" cloudCategory "console.scaleway.com" [ "europe"; "eu"; "generative apis" ]
          [ variant "default" "Generative APIs" "Scaleway" "scaleway"
                "https://api.scaleway.ai/v1" "https://www.scaleway.com/en/generative-apis" "https://console.scaleway.com/iam/api-keys"
                "Scaleway 欧洲云 Generative APIs OpenAI 兼容接口。" [ "SCALEWAY_API_KEY" ] None [] ]

      preset "ovhcloud" "OVHcloud AI Endpoints" "OV" cloudCategory "endpoints.ai.cloud.ovh.net" [ "ovh"; "europe"; "gdpr" ]
          [ variant "default" "AI Endpoints" "OVHcloud" "ovhcloud"
                "https://oai.endpoints.kepler.ai.cloud.ovh.net/v1" "https://endpoints.ai.cloud.ovh.net" "https://endpoints.ai.cloud.ovh.net"
                "OVHcloud 欧洲云合规 Serverless 推理接口。" [ "OVHCLOUD_API_KEY" ] None [] ]

      preset "modelscope" "ModelScope (魔搭)" "MS" cloudCategory "modelscope.cn" [ "魔搭"; "阿里云" ]
          [ variant "default" "推理接口" "ModelScope" "modelscope"
                "https://api-inference.modelscope.cn/v1" "https://modelscope.cn" "https://modelscope.cn/my/myaccesstoken"
                "魔搭社区 OpenAI 兼容 API 推理接口。" [ "MODELSCOPE_API_KEY" ] None [] ]

      preset "gitee-ai" "Gitee AI (模力方舟)" "GA" cloudCategory "ai.gitee.com" [ "模力方舟"; "gitee"; "码云" ]
          [ variant "default" "Serverless API" "Gitee AI" "gitee-ai"
                "https://ai.gitee.com/v1" "https://ai.gitee.com" "https://ai.gitee.com/dashboard/settings/tokens"
                "Gitee AI 模力方舟 OpenAI 兼容 Serverless API。" [ "GITEE_AI_API_KEY" ] None [] ]

      // 本地服务
      preset "ollama" "Ollama" "OL" localCategory "ollama.com" [ "localhost"; "local"; "ollama cloud" ]
          [ variant "default" "本机" "Ollama" "ollama"
                "http://127.0.0.1:11434/v1" "https://ollama.com" ""
                "本机回环服务无需填写密钥；启动 Ollama 后直接点击「获取模型列表」。" [] None []
            variant "cloud" "Ollama Cloud" "Ollama Cloud" "ollama-cloud"
                "https://ollama.com/v1" "https://ollama.com" "https://ollama.com/settings/keys"
                "Ollama 官方云端托管 OpenAI 兼容接口。" [ "OLLAMA_API_KEY" ] None [] ]

      preset "lm-studio" "LM Studio" "LM" localCategory "lmstudio.ai" [ "lmstudio"; "localhost"; "local" ]
          [ variant "default" "本机" "LM Studio" "lm-studio"
                "http://127.0.0.1:1234/v1" "https://lmstudio.ai" ""
                "本机回环服务无需填写密钥；在 LM Studio 加载模型后可自动拉取。" [] None [] ]

      preset "vllm" "vLLM" "vL" localCategory "docs.vllm.ai" [ "localhost"; "local" ]
          [ variant "default" "本机" "vLLM" "vllm"
                "http://127.0.0.1:8000/v1" "https://docs.vllm.ai" ""
                "连接本机 vLLM OpenAI 兼容服务。" [] None [] ]

      preset "llama-cpp" "llama.cpp" "LC" localCategory "github.com/ggml-org" [ "llamacpp"; "localhost"; "local" ]
          [ variant "default" "本机" "llama.cpp" "llama-cpp"
                "http://127.0.0.1:8080/v1" "https://github.com/ggml-org/llama.cpp" ""
                "连接本机 llama-server OpenAI 兼容服务。" [] None [] ]

      preset "litellm" "LiteLLM Proxy" "LL" localCategory "docs.litellm.ai" [ "proxy"; "gateway"; "localhost"; "local" ]
          [ variant "default" "本机代理" "LiteLLM Proxy" "litellm"
                "http://127.0.0.1:4000/v1" "https://docs.litellm.ai" ""
                "连接本机或自托管 LiteLLM Proxy 统一网关；若代理启用了 Master Key，请填写 API Key 或配置 LITELLM_API_KEY。"
                [ "LITELLM_API_KEY" ] None [] ]

      preset "sglang" "SGLang" "SG" localCategory "docs.sglang.ai" [ "localhost"; "local" ]
          [ variant "default" "本机" "SGLang" "sglang"
                "http://127.0.0.1:30000/v1" "https://docs.sglang.ai" ""
                "连接本机 SGLang OpenAI 兼容推理服务。" [] None [] ]

      preset "localai" "LocalAI" "LA" localCategory "localai.io" [ "localhost"; "local" ]
          [ variant "default" "本机" "LocalAI" "localai"
                "http://127.0.0.1:8080/v1" "https://localai.io" ""
                "连接本机 LocalAI OpenAI 兼容服务。" [] None [] ] ]

let customPreset : Preset =
    preset "custom" "自定义配置" "CU" "自定义" "" [ "OpenAI-compatible"; "兼容接口" ]
        [ variant "default" "自定义" "" "" "" "" ""
              "手动填写 OpenAI 兼容 API 请求地址、密钥、自定义请求头与模型列表。" [] None [] ]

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
