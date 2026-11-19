# A Scryfall binding can stand in for a placeholder

Custom local fronts required a placeholder MPC card so that they always had an identity. A front that uses a Scryfall image takes its identity from its Scryfall binding instead and has no placeholder. This is safe for export: a Local File front writes `<id>cards/<file></id>` with the card name and `<sourceType>Local File</sourceType>`, and never writes the placeholder Drive id (`OrderXmlSerializer.Build`). In-app code that assumes a Drive id (thumbnails, dead-link validation, MPC metadata lookup) must skip such cards.
