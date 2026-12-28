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

      preset "bailing" "蚂蚁百灵 (Ant Ling)" "BL" vendorCategory "ant-ling.com" [ "antling"; "百灵"; "ling" ]
          [ variant "default" "官方接口" "蚂蚁百灵" "bailing"
                "https://api.ant-ling.com/v1" "https://www.ant-ling.com" "https://chat.ant-ling.com/platform/api"
                "在百灵 API 控制台创建令牌，作为 API Key 填入。" [ "BAILING_API_TOKEN" ] None
                [ simpleModel "Ling-3.3-flash" "Ling 3.3 Flash" None ] ]

      preset "inception" "Inception" "IN" vendorCategory "inceptionlabs.ai" [ "mercury"; "inception labs" ]
          [ variant "default" "官方接口" "Inception" "inception"
                "https://api.inceptionlabs.ai/v1" "https://www.inceptionlabs.ai" "https://platform.inceptionlabs.ai/dashboard/api-keys"
                "Mercury 扩散语言模型，使用 Inception Platform 的 API Key。" [ "INCEPTION_API_KEY" ] None
                [ simpleModel "mercury-3" "Mercury 3" (Some 1_000_000)
                  simpleModel "mercury-2.5" "Mercury 2.5" (Some 260_000) ] ]

      preset "arcee" "Arcee AI" "AR" vendorCategory "arcee.ai" [ "trinity"; "arceeai" ]
          [ variant "default" "官方接口" "Arcee AI" "arcee"
                "https://api.arcee.ai/api/v1" "https://www.arcee.ai" "https://platform.arcee.ai/api/api-keys"
                "使用 Arcee Platform 密钥访问 Trinity 等模型。" [ "ARCEE_API_KEY" ] None
                [ simpleModel "trinity-large-thinking" "Trinity Large Thinking" None ] ]

      preset "upstage" "Upstage Solar" "UP" vendorCategory "upstage.ai" [ "solar" ]
          [ variant "default" "官方接口" "Upstage Solar" "upstage"
                "https://api.upstage.ai/v1" "https://www.upstage.ai" "https://console.upstage.ai/docs/getting-started"
                "在 Upstage 控制台创建 API Key，调用 Solar 对话模型。" [ "UPSTAGE_API_KEY" ] None
                [ simpleModel "solar-pro-4" "Solar Pro 4" None ] ]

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

      preset "kilo-gateway" "KiloGateway" "KG" thirdPartyCategory "kilo.ai" [ "Kilo AI Gateway"; "Kilo Code"; "kilocode"; "kilo-auto" ]
          [ variant "default" "Kilo AI Gateway" "KiloGateway" "kilo-gateway"
                "https://ai-gateway.kilo.ai/api/v1" "https://kilo.ai/docs/gateway" "https://app.kilo.ai/profile"
                "使用带 kilo-gateway:inference 权限的个人访问令牌。模型 ID 须保留厂商前缀，例如 openai/gpt-5.4-mini。公开模型列表不验证推理权限。"
                [ "KILO_API_KEY" ] None
                [ simpleModel "kilo-auto/efficient" "Kilo Auto Efficient" (Some 1_000_000)
                  simpleModel "openai/gpt-5.4-mini" "GPT-5.4 Mini" (Some 400_000)
                  simpleModel "anthropic/claude-sonnet-4.6" "Claude Sonnet 4.6" (Some 1_000_000) ] ]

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

      preset "poe" "Poe" "PO" thirdPartyCategory "poe.com" [ "quora"; "poe bot" ]
          [ variant "default" "Poe API" "Poe" "poe"
                "https://api.poe.com/v1" "https://poe.com" "https://poe.com/api/keys"
                "使用 Poe API Key，模型 ID 填写 Poe 上的机器人名称。" [ "POE_API_KEY" ] None
                [ simpleModel "gpt-5.4-mini" "GPT-5.4 Mini" (Some 400_000)
                  simpleModel "claude-sonnet-4.6" "Claude Sonnet 4.6" (Some 983_040) ] ]

      preset "aimlapi" "AI/ML API" "AM" thirdPartyCategory "aimlapi.com" [ "ai ml api"; "aiml" ]
          [ variant "default" "OpenAI 兼容接口" "AI/ML API" "aimlapi"
                "https://api.aimlapi.com/v1" "https://aimlapi.com" "https://aimlapi.com/app/keys"
                "请创建有对话接口权限的 API Key，不要使用管理密钥。" [ "AIMLAPI_API_KEY" ] None
                [ simpleModel "openai/gpt-5.4-mini" "GPT-5.4 Mini" (Some 400_000) ] ]

      preset "nano-gpt" "NanoGPT" "NG" thirdPartyCategory "nano-gpt.com" [ "nano gpt" ]
          [ variant "default" "官方接口" "NanoGPT" "nano-gpt"
                "https://api.nano-gpt.com/api/v1" "https://nano-gpt.com" "https://nano-gpt.com/api"
                "如只使用订阅额度，请在 NanoGPT 密钥设置中选择 Subscription only。" [ "NANOGPT_API_KEY"; "NANO_GPT_API_KEY" ] None
                [ simpleModel "z-ai/glm-5.3" "GLM 5.3" (Some 1_048_576) ] ]

      preset "llmgateway" "LLM Gateway" "LG" thirdPartyCategory "llmgateway.io" [ "devpass"; "llm-gateway" ]
          [ variant "default" "全球网关" "LLM Gateway" "llmgateway"
                "https://api.llmgateway.io/v1" "https://llmgateway.io" "https://llmgateway.io/dashboard"
                "使用项目 API Key。选择 auto 自动路由，或指定目录中的模型 ID。" [ "LLM_GATEWAY_API_KEY"; "LLMGATEWAY_API_KEY" ] None
                [ simpleModel "auto" "Auto Route" None
                  simpleModel "gpt-5.4-mini" "GPT-5.4 Mini" (Some 400_000) ] ]

      preset "abacus" "Abacus.AI RouteLLM" "AB" thirdPartyCategory "abacus.ai" [ "chatllm"; "route-llm" ]
          [ variant "default" "自助版" "Abacus.AI RouteLLM" "abacus"
                "https://routellm.abacus.ai/v1" "https://abacus.ai" "https://abacus.ai/app/route-llm-apis"
                "使用 ChatLLM 中的 RouteLLM API Key。企业版请改用工作区专属地址。" [ "ABACUS_API_KEY" ] None
                [ simpleModel "route-llm" "RouteLLM" None
                  simpleModel "route-llm-code" "RouteLLM Code" (Some 1_000_000) ] ]

      preset "synthetic" "Synthetic" "SY" thirdPartyCategory "synthetic.new" [ "syn:"; "hf:" ]
          [ variant "default" "OpenAI 兼容接口" "Synthetic" "synthetic"
                "https://api.synthetic.new/openai/v1" "https://synthetic.new" "https://dev.synthetic.new/docs/api/overview"
                "使用 syn: 别名跟随平台推荐模型，或保留 hf: 前缀指定模型。" [ "SYNTHETIC_API_KEY" ] None
                [ simpleModel "syn:large:text" "Synthetic Large" None
                  simpleModel "hf:openai/gpt-oss-120b" "GPT-OSS 120B" (Some 131_072) ] ]

      preset "nearai" "NEAR AI Cloud" "NA" thirdPartyCategory "cloud.near.ai" [ "nearai"; "near-ai" ]
          [ variant "default" "OpenAI 兼容接口" "NEAR AI Cloud" "nearai"
                "https://cloud-api.near.ai/v1" "https://near.ai" "https://cloud.near.ai"
                "在 NEAR AI Cloud 的 API Keys 页面创建密钥。此连接使用标准 HTTPS 接口。" [ "NEARAI_API_KEY" ] None
                [ simpleModel "z-ai/glm-5.3-flash" "GLM 5.3 Flash" (Some 1_048_576) ] ]

      preset "io-net" "io.net Intelligence" "IO" thirdPartyCategory "io.net" [ "io intelligence"; "ionet" ]
          [ variant "default" "IO Intelligence" "io.net Intelligence" "io-net"
                "https://api.intelligence.io.solutions/api/v1" "https://io.net" "https://ai.io.net/ai/api-keys"
                "使用 IO Intelligence 密钥，保留模型 ID 中的组织名和大小写。" [ "IOINTELLIGENCE_API_KEY" ] None
                [ simpleModel "meta-llama/Llama-3.3-70B-Instruct" "Llama 3.3 70B Instruct" (Some 128_000) ] ]

      preset "prime" "Prime Intellect" "PI" thirdPartyCategory "primeintellect.ai" [ "prime inference"; "pinference" ]
          [ variant "default" "Prime Inference" "Prime Intellect" "prime"
                "https://api.pinference.ai/api/v1" "https://www.primeintellect.ai" "https://app.primeintellect.ai/dashboard/tokens"
                "请为 Prime API Key 开启 Inference 权限。模型目录同时包含托管和网关模型。" [ "PRIME_API_KEY" ] None
                [ simpleModel "PrimeIntellect/INTELLECT-4" "INTELLECT-4" (Some 1_048_576) ] ]

      // 云服务商
      preset "amazon-bedrock" "Amazon Bedrock" "AWS" cloudCategory "aws.amazon.com" [ "aws"; "bedrock-mantle"; "亚马逊" ]
          [ variant "mantle" "Bedrock Mantle (us-east-1)" "Amazon Bedrock" "amazon-bedrock"
                "https://bedrock-mantle.us-east-1.api.aws/v1" "https://aws.amazon.com/bedrock/" "https://console.aws.amazon.com/bedrock/home?region=us-east-1#/api-keys"
                "使用 us-east-1 的 Bedrock API Key，不是 AWS 访问密钥对。切换区域时请同步修改地址和密钥，选择支持 /v1/chat/completions 的模型。"
                [ "AWS_BEARER_TOKEN_BEDROCK" ] None [ simpleModel "openai.gpt-oss-120b" "GPT-OSS 120B" (Some 131_072) ] ]

      preset "huawei-maas" "华为云 MaaS" "HW" cloudCategory "huaweicloud.com" [ "huawei"; "modelarts"; "盘古"; "openpangu" ]
          [ variant "default" "西南-贵阳一" "华为云 MaaS" "huawei-maas"
                "https://api.modelarts-maas.com/openai/v1" "https://www.huaweicloud.com" "https://support.huaweicloud.com/console-functions-maas/maas_0001.html"
                "使用华为云 MaaS 的 API Key。若无法获取列表，请按模型广场中的 model 参数填写。" [ "MAAS_API_KEY" ] None
                [ simpleModel "glm-5.3" "GLM 5.3" (Some 1_048_576)
                  simpleModel "openpangu-2.1-pro" "openPangu 2.1 Pro" None ] ]

      preset "qiniu-ai" "七牛云 AI" "QN" cloudCategory "qiniu.com" [ "qiniu"; "qnaigc"; "七牛" ]
          [ variant "default" "大模型推理" "七牛云 AI" "qiniu-ai"
                "https://api.qnaigc.com/v1" "https://www.qiniu.com" "https://portal.qiniu.com/ai-inference/api-key"
                "使用七牛云 AI 大模型推理密钥，不是对象存储的访问密钥。" [ "QINIU_API_KEY" ] None
                [ simpleModel "qwen3-max" "Qwen3 Max" (Some 262_144) ] ]

      preset "digitalocean" "DigitalOcean Inference" "DO" cloudCategory "digitalocean.com" [ "gradient"; "do-ai" ]
          [ variant "default" "Serverless Inference" "DigitalOcean Inference" "digitalocean"
                "https://inference.do-ai.run/v1" "https://www.digitalocean.com" "https://cloud.digitalocean.com/model-studio/manage-keys"
                "使用 Model Access Key。inference-router 会为每次请求自动选择模型。" [ "DIGITALOCEAN_INFERENCE_KEY" ] None
                [ simpleModel "inference-router" "Inference Router" None ] ]

      preset "coreweave" "CoreWeave Inference" "CW" cloudCategory "coreweave.com" [ "wandb"; "W&B"; "weights and biases"; "forge" ]
          [ variant "default" "Serverless Inference" "CoreWeave Inference" "coreweave"
                "https://api.inference.wandb.ai/v1" "https://www.coreweave.com" "https://forge.coreweave.com/settings"
                "使用 Forge API Key。可在高级选项添加 OpenAI-Project 请求头指定团队和项目。" [ "WANDB_API_KEY" ] None
                [ simpleModel "meta-llama/Llama-3.3-70B-Instruct" "Llama 3.3 70B Instruct" (Some 131_072) ] ]

      preset "vultr" "Vultr Inference" "VU" cloudCategory "vultr.com" [ "vultrinference"; "serverless inference" ]
          [ variant "default" "Serverless Inference" "Vultr Inference" "vultr"
                "https://api.vultrinference.com/v1" "https://www.vultr.com" "https://docs.vultr.com/products/compute/serverless-inference/management/connection"
                "请在 Serverless Inference 订阅详情页复制专用 API Key。" [ "VULTR_INFERENCE_API_KEY" ] None
                [ simpleModel "glm-5.3-flash" "GLM 5.3 Flash" (Some 1_048_576) ] ]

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
