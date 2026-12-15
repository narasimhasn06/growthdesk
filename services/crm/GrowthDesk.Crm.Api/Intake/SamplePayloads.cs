using GrowthDesk.Crm.Api.Data;

namespace GrowthDesk.Crm.Api.Intake;

/// One fixed, fictional lead per source kind, for the "Send a sample" button and the tests.
/// Fixed on purpose: the first send creates a contact, a second send shows de-duplication
/// (a merge for forms and quizzes, a Duplicate for Zillow and Meta, which carry their own lead ids).
/// Phones are in the UK and US drama ranges, written with +country so every workspace reads them the same.
/// Day 5: the form sample ticks the general consent box (with its wording) and the quiz sample the SMS box.
public static class SamplePayloads
{
    public static string For(IntakeKind kind) => kind switch
    {
        IntakeKind.Quiz => """
            {
              "quiz": "What's my home worth?",
              "result": "Ready to sell in 3 months",
              "score": 82,
              "name": "Oscar Lane",
              "email": "oscar.lane@example.net",
              "phone": "+44 7700 900151",
              "answers": { "Property type": "Semi-detached", "Bedrooms": "3", "Timeline": "0-3 months" },
              "sms_consent": true
            }
            """,
        IntakeKind.Zillow => """
            {
              "leadId": "ZL-DEMO-1001",
              "leadType": "Buyer",
              "contact": { "name": "Maya Collins", "email": "maya.collins@example.org", "phone": "+1 202 555 0152" },
              "message": "Is the flat on Quayside still available? We'd like a viewing this weekend.",
              "property": { "address": "48 Quayside, Kingsbridge", "price": 310000, "listingId": "QS-48" }
            }
            """,
        IntakeKind.MetaLeadAd => """
            {
              "object": "page",
              "entry": [{
                "id": "PAGE-DEMO",
                "time": 1765700000,
                "changes": [{
                  "field": "leadgen",
                  "value": {
                    "leadgen_id": "META-DEMO-2001",
                    "form_id": "FORM-DEMO",
                    "form_name": "Spring valuation offer",
                    "ad_name": "Free valuation - Kingsbridge",
                    "field_data": [
                      { "name": "full_name", "values": ["Ibrahim Saeed"] },
                      { "name": "email", "values": ["ibrahim.saeed@example.com"] },
                      { "name": "phone_number", "values": ["+44 7700 900153"] },
                      { "name": "when_are_you_looking_to_sell", "values": ["Within 6 months"] }
                    ]
                  }
                }]
              }]
            }
            """,
        IntakeKind.Api => """
            {
              "firstName": "Tessa",
              "lastName": "Grey",
              "email": "tessa.grey@example.net",
              "phone": "+44 7700 900154",
              "tags": ["n8n"],
              "source": "n8n workflow",
              "message": "Sent by the GrowthDesk lead-intake workflow."
            }
            """,
        _ => """
            {
              "firstName": "Nina",
              "lastName": "Brooks",
              "email": "nina.brooks@example.com",
              "phone": "+44 7700 900150",
              "message": "Hi, I'd like a valuation for my 2-bed flat near the station.",
              "tags": ["website"],
              "utm_source": "google",
              "consent": "yes",
              "consent_text": "Keep me updated about my enquiry by email and text. Reply STOP to opt out."
            }
            """,
    };
}
