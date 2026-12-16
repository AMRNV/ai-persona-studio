# Phase 0 — Research findings

Researched 2026-12-16. Many official policy sites (runpod.io, huggingface.co, fanvue.com, aws.amazon.com, developers.facebook.com, openrouter.ai) were **not reachable** from the research environment, so several findings come from search-engine summaries or third-party pages. Each item says how well it's verified:

- ✅ **Verified**: read from the official source.
- ⚠️ **Secondary**: from search summaries or third-party sites; must be confirmed on the official page.
- ❓ **Unknown**: couldn't find; needs a direct check or written confirmation from the provider.

**This is not legal advice.** The decisions that depend on a provider's terms should be confirmed **in writing** (support ticket / email) before money or content goes in. Draft questions are in §9.

---

## 1. GPU provider — ⚠️ **the PRD's RunPod plan is at risk**

| Finding | Status |
|---|---|
| A third-party tracker quotes RunPod's Terms of Service listing *"pornography or graphic adult content, images, or other adult products"* among unauthorized content, and a clause requiring content not be *"obscene, lewd, lascivious…"*. Another third-party guide says RunPod's terms don't state a clear NSFW yes/no. | ⚠️ conflicting — [ConductAtlas: RunPod prohibited content](https://conductatlas.com/platform/runpod/runpod-terms-of-service/prohibited-content-categories-in-service/), [cling-ai.com](https://cling-ai.com/blog/runpod-nsfw-policy-adult-content-allowed-2026) |
| RunPod Serverless bills per second from worker start to stop; idle flex workers aren't billed. 24 GB flex price quoted at roughly $0.69–0.94/hr. | ⚠️ [RunPod serverless pricing docs](https://docs.runpod.io/serverless/pricing) |
| AWS SageMaker **asynchronous inference** can scale to **zero** instances when idle; suits jobs of minutes with payloads up to 1 GB. Real-time endpoints can't scale to zero (except via inference components). | ⚠️ [AWS blog: scale down to zero](https://aws.amazon.com/blogs/machine-learning/unlock-cost-savings-with-the-new-scale-down-to-zero-feature-in-amazon-sagemaker-inference), [SageMaker async docs](https://docs.aws.amazon.com/sagemaker/latest/dg/async-inference.html) |
| Some GPU/API vendors explicitly allow adult output for adult users (e.g. deAPI). | ⚠️ [deAPI terms](https://deapi.ai/terms-of-service) |

**Consequence → [ADR-0004](adr/0004-gpu-provider.md):** the GPU provider stays behind `IImageGenerationProvider`. Primary candidate becomes **AWS SageMaker async inference** (same vendor as NSFW storage, scales to zero), with RunPod kept only if RunPod confirms in writing that lawful adult content is allowed.

## 2. Cloud terms for adult content

| Finding | Status |
|---|---|
| **Azure**: the Microsoft Product Terms *Acceptable Use Policy* (which governs enterprise Online Services) prohibits illegal use, violating others' rights, spam/malware — it **does not mention** nudity or pornography. | ✅ [Microsoft Product Terms — Online Services](https://www.microsoft.com/licensing/terms/product/ForOnlineServices/all) |
| Microsoft's **Digital Safety** policy says *"Do not use Microsoft's products and services to generate, publicly display, or share inappropriate content. This includes nudity and pornography."* Its scope is described as *"Microsoft's consumer online products, websites, and services"*; it doesn't say whether it covers Azure. | ✅ [Extended product policies](https://www.microsoft.com/DigitalSafety/policies/extended-product-policies), [Digital Safety overview](https://www.microsoft.com/en-us/digitalsafety/policies) |
| Microsoft AI services (Azure OpenAI etc.) have an extra Code of Conduct restricting erotic/companion chatbots. | ⚠️ [Azure OpenAI code of conduct](https://learn.microsoft.com/legal/cognitive-services/openai/code-of-conduct) |
| **AWS**: the AUP prohibits illegal, harmful and *obscene* content and image-based sexual abuse; S3 isn't among the services whose Service Terms mention "Adult Content" (community answer). | ⚠️ [AWS AUP](https://aws.amazon.com/aup), [re:Post: adult content storage](https://repost.aws/questions/QUpSIaut6VT_214rcuGMfyMw/adult-content-storage) |

**Consequence:** the PRD design (no explicit images or text stored on Azure) stands. One residual issue: the **chat worker running on Azure processes explicit DM text in memory** on its way to the LLM. → [ADR-0002](adr/0002-hosting-azure.md) makes the worker deployable on AWS as well, so the NSFW chat path can move off Azure without code changes if Microsoft says no. **Don't use Azure OpenAI** for persona chat.

## 3. Image models and licences

| Model / component | Commercial use | Status |
|---|---|---|
| **SDXL 1.0** (CreativeML Open RAIL++-M) | Allowed, subject to the use restrictions in Attachment A (must be passed on to derivatives). Check Attachment A wording on sexual content. | ⚠️ |
| SDXL community fine-tunes (photoreal / stylised checkpoints) | Each has its **own** licence; check per model before registering. | ❓ |
| **FLUX.1 [dev]** | Licence v2.0 (Nov 2025) allows **outputs** for commercial purposes, but **running the model commercially needs a paid Self-Hosted Commercial License** from Black Forest Labs. | ⚠️ [BFL non-commercial licence](https://bfl.ai/legal/non-commercial-license-terms), [BFL self-hosted commercial licence](https://bfl.ai/legal/self-hosted-commercial-license-terms) |
| FLUX.1 [schnell] | Believed Apache 2.0. | ❓ |
| **InstantID** | Code Apache 2.0, but its checkpoints are *"for research purposes only"* and it depends on InsightFace face models. | ✅ [InstantID repo](https://github.com/InstantID/InstantID) |
| **InsightFace** models (antelopev2, buffalo_l…) | *"available for non-commercial research purposes only"*; commercial licence available by contacting InsightFace. | ✅ [InsightFace repo](https://github.com/deepinsight/insightface) |
| IP-Adapter **FaceID** | Depends on InsightFace → treat as **non-commercial**. | ⚠️ (inferred) |
| Plain IP-Adapter (CLIP image encoder) | Believed Apache 2.0. | ❓ |

**Consequence → [ADR-0005](adr/0005-image-models-and-consistency.md):** the consistency stack drops InstantID / IP-Adapter FaceID. It uses **character LoRAs (main identity carrier) + plain IP-Adapter + inpainting**. FLUX.1 [dev] is out unless the licence is bought. Face-similarity QC (v2) needs a face model with a commercial licence (buy InsightFace's, or find an alternative).

## 4. Chat LLM provider

| Finding | Status |
|---|---|
| OpenRouter screens for CSAM on all traffic, including zero-data-retention requests; otherwise routing is model-dependent and each **upstream provider's** policy applies. Some models are described as unfiltered. | ⚠️ [OpenRouter CSAM screening](https://openrouter.ai/blog/announcements/csam-screening/), [NovelCrafter NSFW models](https://novelcrafter.com/help/docs/ai/nsfw-models) |
| Mainstream lab models often refuse or water down adult roleplay. | ⚠️ |

**Consequence → [ADR-0006](adr/0006-chat-llm-provider.md):** a single OpenAI-compatible provider interface. Phase 0 test: (a) OpenRouter with a model whose upstream terms allow adult content, vs. (b) a self-hosted open-weights model (Apache-2.0 licence) on the GPU provider. Pick per character on quality, cost and terms. **The safety classifiers can use a different, stricter model** than persona chat.

## 5. Fanvue

| Finding | Status |
|---|---|
| Fanvue has a public API: OAuth 2.0 authorization code + PKCE; creators must pass KYC and create an app in the "Builder" developer area; production hosts `auth.fanvue.com` / `api.fanvue.com`; scopes such as `read:self`. Third-party guides mention an `X-Fanvue-API-Version` header. | ⚠️ [Fanvue API docs](https://api.fanvue.com/docs/authentication/overview), [Nango: Fanvue OAuth app](https://nango.dev/docs/api-integrations/fanvue/how-to-register-your-own-fanvue-oauth-app) |
| The API usage policy page mentions an `X-Fanvue-API-Key` header — conflicts with the OAuth-only docs (possibly older). | ⚠️ [Fanvue API policy](https://legal.fanvue.com/api-policy) |
| Which operations exist (posts with media, PPV pricing, chats, paid DMs, earnings, webhooks) | ❓ — docs unreachable from here |
| AI-generated content is allowed and AI creators are a recognised, verified category; AI media must be clearly disclosed (watermark, caption, message or bio). | ⚠️ [Fanvue help: AI content](https://help.fanvue.com/en/articles/8442803-ai-generated-content), [Community guidelines](https://legal.fanvue.com/community-guidelines) |

**Consequence → [ADR-0007](adr/0007-platform-integrations.md):** build the Fanvue adapter against OAuth/PKCE; **export mode stays first-class** until the operation list is confirmed with a real creator account.

## 6. Instagram / Meta

| Finding | Status |
|---|---|
| **New (2 Dec 2026):** Instagram and Facebook now **require** a label on photorealistic AI-generated **images** (previously video/audio only). Unlabelled realistic AI posts become ineligible for recommendations; the label itself doesn't reduce reach. Instagram warns before publishing when files carry C2PA/IPTC AI signals. Obviously stylised art is exempt. | ⚠️ [TechCrunch](https://techcrunch.com/2026/12/02/instagram-cracks-down-on-undisclosed-realistic-ai-generated-content/), [PetaPixel](https://petapixel.com/2026/12/03/ai-generated-photos-that-look-real-now-require-a-label-on-instagram/) |
| Messaging API: a **24-hour standard messaging window** after the user's last message (promotional content allowed inside it). Outside it only tagged, non-promotional messages; the Human Agent tag allows up to 7 days for human replies and needs app review. Apps must offer an **escalation path to a human**. | ⚠️ [Meta: Instagram messaging overview](https://developers.facebook.com/documentation/business-messaging/instagram-messaging/overview), [Messenger/IG policy](https://developers.facebook.com/docs/messenger-platform/policy/policy-overview) |

**Consequences:**
- Instagram posts always carry the AI label + C2PA metadata (already in the PRD; now mandatory, not just good practice). Whether the Graph API can set the label field needs a check.
- **Characters can't start conversations on Instagram** or send nudges/check-ins more than 24 h after the fan's last message. Growth nudges and graduation check-ins on Instagram only happen inside the window. The operator approval queue counts as the human escalation path.

## 7. Advertising rules (Canada)

| Finding | Status |
|---|---|
| The Competition Act's deceptive-marketing rules apply to influencer marketing, including AI-generated content. | ⚠️ [Competition Bureau 2019 notice](https://www.canada.ca/en/competition-bureau/news/2019/12/influencer-marketing-businesses-and-influencers-must-be-transparent-when-advertising-on-social-media.html), [Gowling WLG](https://gowlingwlg.com/en/insights-resources/articles/2025/updated-influencer-marketing-disclosure-guidelines-in-canada) |
| **Ad Standards (Oct 2025)**: AI influencers follow the same material-connection disclosure rules, and should be labelled (e.g. #AIinfluencer, #virtualinfluencer, #AIcreated). An AI influencer **can't give a testimonial about something it can't experience**. | ⚠️ [Ad Standards guidelines PDF](https://adstandards.ca/wp-content/uploads/Ad-Standards-Influencer-Marketing-Disclosure-Guidelines-2025-10-08.pdf) |

**Consequence:** matches PRD §8.7. Brand-deal captions add `#ad` + `#AIinfluencer`; no experience-based claims.

## 8. Changes to the PRD
- §7.1 / §13: RunPod → GPU provider decided in ADR-0004 (SageMaker async primary candidate).
- §7.2: consistency stack without InstantID / FaceID.
- §11 + §10.4 + §10.7: Instagram 24-hour messaging window.
- §13.2: chat worker deployable on Azure or AWS; no Azure OpenAI.
- §19: new risks (GPU vendor terms, model licences).

## 9. Written confirmations to request (operator)
1. **RunPod support**: *"We generate lawful, AI-generated adult content (fictional adults only, no real people) for publication on adult subscription platforms, using RunPod Serverless. Is this permitted under your Terms of Service and Acceptable Use Policy?"*
2. **AWS support** (S3 + SageMaker): same question, naming S3 and SageMaker asynchronous inference. Also request a **SageMaker GPU instance quota** (new accounts often start at 0).
3. **Microsoft support**: *"Our Azure-hosted application stores only SFW content, but its backend processes (in memory, without storing) text messages of an adult nature on their way to a third-party AI service. Is this compatible with the Microsoft Product Terms for Azure?"*
4. **Fanvue developer support**: list of API operations available to creator apps (posting with media, PPV pricing, chats, paid media in chats, mass messages, earnings, webhooks), rate limits, and whether AI-assisted chat replies are allowed and how they must be disclosed.
5. **Meta**: whether the Graph API content-publishing endpoint can set the "AI info" label.
