# Types and severities of errors, the same in all our programs

Owner 2026-12-26 01:12-01:16 MSK: «если есть какие-то ошибки или варнинги, приложение должно сразу отправлять отчёт, а варнинги и ошибки, как в Запрет GUI, мы храним отдельно, чтобы сразу видеть», «чтобы у каждого был тип ошибки и её критичность», «одинаково, это важно».

- **One file**: `src/Kvn.Services/Problems/problem-types.json` (codes, Russian names, severities, rules). Android holds the same bytes, both repositories test the hash; Zapret GUI (chat c_1oy8cyq9m2) uses the codes, names and severities and adds its own. A change goes into both KVN repositories in one task.
- **Severity**: warning = the program got round it or is slow, error = what was asked for did not work, critical = the program or its core stopped (an exception that was caught, or one of a forgotten task, is `app.crash` with severity error: the program goes on). Default by the level of the line; `level` itself is not replaced.
- **Type**: the first rule that matches the source and the words; no rule = `other`, never a guess. All 351 WARN/ERROR lines of the seven real journals we have get a type.
- **Kept apart**: `logs\problems.json` (the list of the page, 200 entries, 14 days, one entry per signature) and `logs\errors.log` (every line with severity and type); both go into the support archive.
- **At once**: a new signature is sent in 8-14 s with everything gathered by then, repeats wait for the 15-minute window, at most 20 urgent sends an hour (the intake counts signatures: 1200 an hour per install).
- **To the service**: `category` and `severity` are app_error schema 3. The intake (c_m0ioo1n8ee) takes it since 26.12.2026 01:53 MSK, on by default from Windows 1.0.24 and the first Android after 0.7.26. The fields and the number of the schema change together: any other value, or the fields in schema 2, refuses the whole batch. Reading: `errors -severity critical`, `errors -category core`.
