# WhatsApp for the evening summary: the options

All pages read on **25/12/2026**. Nothing is built yet: CaratFlow has only the senders "off" and "test folder" (D23 in `decisions.md`). Read the prices again before choosing.

**Recommendation: Meta directly.** One message per branch and evening is so little that a reseller's monthly fee costs far more than the messages, and one company fewer sees the shop's figures. The price is more work at the start.

> ⚠ **reseller** = a price read only on a reseller's page, not at Meta. Meta's own rate card in rupees could not be opened, so **no price per message for India below is confirmed by Meta**.

## Compared

| | Meta directly (Cloud API) | AiSensy | Interakt | Twilio | Gupshup | WhatsApp Business app |
|---|---|---|---|---|---|---|
| Can CaratFlow send by itself? | Yes | Not checked | Yes, with Growth or higher | Yes | Yes | **No** sending interface found |
| Monthly fee | None found | Not readable | ⚠ reseller: Growth ₹2,799, Advanced ₹3,799 (Starter, ₹999, is for Instagram only) | None found | None found | Not found |
| Per utility message, India | Not readable at Meta | ⚠ reseller: ₹0.145 (from 01/10/2026) | ⚠ reseller: ₹0.115 + 18% GST | ⚠ reseller: Meta's price (India not found) + $0.005 | ⚠ reseller: Meta's price (India not found) + $0.001 | – |
| Per marketing message, India | Not readable at Meta | ⚠ reseller: ₹1.09 | Not noted | Not found | Not found | – |
| Who can see the text | Meta | Meta and AiSensy | Meta and Interakt | Meta and Twilio | Meta and Gupshup | – |

- **The two utility prices don't agree** (₹0.145 and ₹0.115). Which one is Meta's own could not be checked.
- AiSensy's monthly fee was not readable on its page. A search result named "from ₹1,500"; unverified.
- Twilio calls its price "current as of September 2026".

**What it would cost:** 30 messages a month at ₹0.115 to ₹0.145 are about **₹3.50 to ₹4.50 per branch and month**, before GST. ⚠ reseller prices. If Meta counts the message as marketing, it is about ₹33 (30 × ₹1.09).

## What Meta needs
- A business portfolio and a WhatsApp Business account with a payment method.
- A phone number for the sender that can receive an SMS or a call, and that is not in use on WhatsApp. A number that is must be deleted there first. So: not the shop's everyday WhatsApp number.
- A PIN for two-step verification.
- A new portfolio may write to 250 different people in 24 hours and have 2 numbers. One owner per branch is far below that.

## Prices and dates at Meta
- Charged per message since 01/07/2025.
- Since 01/10/2026 utility messages inside an open conversation and service messages cost money too; 1,000 service messages per number and month are free.
- Accounts billed in rupees must be migrated by 31/12/2026. No change of the rupee prices for India is announced for 01/01/2027.
- GST is not mentioned on the pages read.

## Message templates
- Outside the 24 hours after the owner last wrote, only an approved template may be sent. That is our case every evening.
- Text up to 1,024 characters (our message keeps to that), header and footer 60. Review takes up to 24 hours.
- "Utility" must not advertise anything. Meta may change the category to marketing, which costs more.
- **Open:** our message is a list of lines that changes every day. Whether one variable may hold line breaks was not found on the pages read. This decides how the template looks, so test it first.

## The owner's permission
WhatsApp's rules ask that the person gave their number and agreed to get messages. The switch on the settings page is that agreement. The number must also be proven: a code sent to it, before the first summary.

## Who may see the content
- The Cloud API runs at Meta. Meta manages the encryption keys there, so Meta's systems can read the text; Meta calls itself a processor.
- Messages are kept for at most 30 days.
- India can be chosen for storage. Processing may still happen abroad, for up to 60 minutes.
- With a reseller, that company sees the text too, under its own rules (not read).
- So the message holds the shop's figures and staff names, and never customer names, phones, PAN or the reason of a void.

## What the real sender must solve
1. **Never twice.** No key was found on Meta's send page that would make a repeated request harmless. After an interruption `FindAsync` can then only say "can't tell", and the message ends as UNKNOWN instead of being sent again. Meta's delivery reports could improve that; they need an address of ours that Meta can reach.
2. Prove the owner's number (above).
3. The access key belongs in the server's environment, never in the database or the repo.
4. Never log Meta's error texts: they may hold the number.

## Pages
**Meta** (developers.facebook.com/documentation/business-messaging/whatsapp/…)
- [Get started](https://developers.facebook.com/documentation/business-messaging/whatsapp/get-started) · [Phone numbers](https://developers.facebook.com/documentation/business-messaging/whatsapp/business-phone-numbers/phone-numbers) · [Messaging limits](https://developers.facebook.com/documentation/business-messaging/whatsapp/messaging-limits) · [Send messages](https://developers.facebook.com/documentation/business-messaging/whatsapp/messages/send-messages)
- [Pricing](https://developers.facebook.com/documentation/business-messaging/whatsapp/pricing) · [Pricing of non-template messages](https://developers.facebook.com/documentation/business-messaging/whatsapp/pricing/non-template-messages)
- [Templates](https://developers.facebook.com/documentation/business-messaging/whatsapp/templates/overview) · [Categories](https://developers.facebook.com/documentation/business-messaging/whatsapp/templates/template-categorization) · [Components](https://developers.facebook.com/documentation/business-messaging/whatsapp/templates/components)
- [Privacy and security](https://developers.facebook.com/documentation/business-messaging/whatsapp/data-privacy-and-security/) · [Local storage](https://developers.facebook.com/documentation/business-messaging/whatsapp/local-storage)
- [WhatsApp Business policy](https://whatsappbusiness.com/policy/) · [WhatsApp Business app](https://whatsappbusiness.com/products/business-app/)

**Resellers**
- [AiSensy pricing](https://aisensy.com/pricing) · [Interakt API pricing](https://www.interakt.shop/whatsapp-business-api/whatsapp-business-api-pricing/) · [Interakt plans](https://www.interakt.shop/pricing/) · [Twilio pricing](https://www.twilio.com/en-us/whatsapp/pricing) · [Gupshup pricing](https://www.gupshup.ai/channels/self-serve/whatsapp/pricing)
