USE [PhysLIMSDB]
GO
DELETE FROM [core].[ReportCategoryLabAssignments]
GO
DELETE FROM [core].[ReportCategories]
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'7d03e3c5-00a6-4dc5-91c1-010e0d2cc747', N'ZK', N'ZK', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:18:30.3450431+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-507c-78a2-96f5-02896da110a0', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'a0095907-0424-4065-8273-02c0cb3b3f25', N'HF', N'HF', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:49:18.9006202+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03863-97b6-76fa-805e-22b2694ef791', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'7165698a-f683-4d1d-a8e2-05bdb6c019e8', N'XB', N'XB', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:14:11.9078278+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03864-3d8b-7f03-a5e4-45c1054fa9e9', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'acf02958-c22e-493e-9216-0b712e78267d', N'RM', N'RM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:07:24.1902698+00:00' AS DateTimeOffset), N'sysadmin', CAST(N'2026-11-23T07:08:52.5032739+00:00' AS DateTimeOffset), N'sysadmin', 1, N'01a03866-5276-71c3-a0f9-28fac9732d6d', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'b2da7881-2d76-4b11-9e3d-0bb6ead9f414', N'KV', N'KV', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:59:54.9560322+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a0386a-2379-74cd-adb9-437a9349baa1', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'bef7294c-da12-4f88-9d53-0ce6e938fb14', N'TK', N'TK', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:10:15.9689221+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03864-80e9-7e8f-936e-abdcc56ab3a0', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'9538f6c5-95ef-4305-ab6e-18895f1978ce', N'ZG', N'ZG', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:18:10.3667332+00:00' AS DateTimeOffset), N'sysadmin', CAST(N'2026-11-23T07:20:06.0827524+00:00' AS DateTimeOffset), N'sysadmin', 1, N'01a03865-507c-78a2-96f5-02896da110a0', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'ee15d345-95f7-43e1-9b15-1b3dda9734b7', N'NS', N'NS', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:02:24.7750200+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-ee14-7a26-9f99-5a02a8dd5088', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'77275cc6-56e5-4bbf-b6e6-1c8544432779', N'NB', N'NB', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:01:20.2864123+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-ee14-7a26-9f99-5a02a8dd5088', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'fbefbf55-fd76-41b2-bdea-1d4a86c2f516', N'KQ', N'KQ', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:58:16.2507507+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a0386a-2379-74cd-adb9-437a9349baa1', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'1c239469-e87b-49de-aad1-1efcd398315f', N'ZB', N'ZB', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:17:52.0730326+00:00' AS DateTimeOffset), N'sysadmin', CAST(N'2026-11-23T07:20:11.1963929+00:00' AS DateTimeOffset), N'sysadmin', 1, N'01a03865-507c-78a2-96f5-02896da110a0', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'bed10874-0ca5-40a5-926e-2274678065df', N'NZ', N'NZ', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:03:50.8085455+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-ee14-7a26-9f99-5a02a8dd5088', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'29e778dc-f54f-45b6-8c73-2849839c5860', N'IM', N'IM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:54:39.6435999+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03866-992f-7a87-813d-3edd471bab9e', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'ee0def11-1660-4282-8716-2a24afc91617', N'XK', N'XK', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:14:27.1615008+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03864-3d8b-7f03-a5e4-45c1054fa9e9', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'a0e63478-ea89-4cbb-b483-2ad7457c3560', N'HV', N'HV', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:52:17.7552415+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03869-8a98-7a80-8161-eb272676a19f', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'0a123b72-0033-4272-9f92-2d0b0b10639c', N'TB', N'TB', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:11:45.9703949+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03869-e7a1-7b73-81f3-2c0bde4f4ab5', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'bc4a939c-ad5f-4194-9285-2ecac1d17abf', N'QK', N'QK', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:05:00.7143287+00:00' AS DateTimeOffset), N'sysadmin', CAST(N'2026-11-23T07:08:57.7025014+00:00' AS DateTimeOffset), N'sysadmin', 1, N'01a03865-07ae-7dfa-8e9f-b22ccd7ec0e2', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'484ba270-3f71-4b11-884d-30234cabfc9f', N'RK', N'RK', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:07:05.7703310+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03866-5276-71c3-a0f9-28fac9732d6d', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'118514e6-77a1-4f43-8c96-3711c5302aef', N'KZ', N'KZ', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:00:12.9420659+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a0386a-2379-74cd-adb9-437a9349baa1', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'097f0a78-ae14-4855-89ec-38221194269d', N'IK', N'IK', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:54:10.6115394+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03866-992f-7a87-813d-3edd471bab9e', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'9f1462f0-f64e-4426-8ac5-3cba9de63ef3', N'GB', N'GB', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:45:50.2753687+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03863-f1d0-781b-a90d-7ee8edaf70f7', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'e2a403ba-6a76-43be-a449-3f2d8e86506f', N'ZZ', N'ZZ', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:19:44.6227545+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-507c-78a2-96f5-02896da110a0', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'bbf8af91-2a51-448b-ad8c-40d9dcf99c94', N'BT', N'BT', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:09:45.7235134+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, NULL, N'Global', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'8b1b61d3-13f5-4fa5-9002-41db50abed31', N'HM', N'HM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:50:34.0482493+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03863-97b6-76fa-805e-22b2694ef791', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'4f096a10-5e9f-4c59-9781-46ce7cfb2014', N'DV', N'DV', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:43:58.8569736+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03864-c830-7460-a3eb-94d9632036d6', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'06c65315-c63e-4f5c-9ce0-487ff37a9fd5', N'QZ', N'QZ', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:05:54.9709640+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-07ae-7dfa-8e9f-b22ccd7ec0e2', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'c7b00ecd-c51e-4615-a804-503f51693b47', N'ZM', N'ZM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:18:49.3614407+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-507c-78a2-96f5-02896da110a0', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'19210d16-9d19-4b32-b533-5061c1deefd7', N'KM', N'KM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:57:46.7004238+00:00' AS DateTimeOffset), N'sysadmin', CAST(N'2026-11-23T07:02:51.4468667+00:00' AS DateTimeOffset), N'sysadmin', 1, N'01a03868-a84e-72f4-9647-037a2937bfdd', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'04c98d38-25eb-4f74-baa5-534f023b0dbd', N'NK', N'NK', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:01:41.3800351+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-ee14-7a26-9f99-5a02a8dd5088', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'9c6373ac-c83e-41b7-890e-5418db52b8fb', N'XV', N'XV', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:16:49.9832785+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03864-3d8b-7f03-a5e4-45c1054fa9e9', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'a51d3031-b725-4bea-a33c-58d9f3a049c2', N'QS', N'QS', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:05:38.0020579+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-07ae-7dfa-8e9f-b22ccd7ec0e2', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'c32dca63-0cc0-443a-81dc-5908ab09b6ec', N'DZ', N'DZ', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:44:25.5654762+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03864-c830-7460-a3eb-94d9632036d6', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'd55c838a-3cad-4a4a-8b0a-6543a7016bdc', N'KR', N'KR', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:58:40.5505400+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a0386a-2379-74cd-adb9-437a9349baa1', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'76ddc4f7-2c96-4f5b-9fe0-66095168ece6', N'IB', N'IB', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:53:46.9680902+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03866-992f-7a87-813d-3edd471bab9e', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'1518119a-14de-4984-80c8-66a46761e533', N'DS', N'DS', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:42:48.2826297+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03864-c830-7460-a3eb-94d9632036d6', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'3e12ff6b-17ba-4b64-838d-66e69787c428', N'XZ', N'XZ', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:17:04.8565771+00:00' AS DateTimeOffset), N'sysadmin', CAST(N'2026-11-23T07:20:17.2058795+00:00' AS DateTimeOffset), N'sysadmin', 1, N'01a03864-3d8b-7f03-a5e4-45c1054fa9e9', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'04e1a93b-383f-460e-b305-6d3c85424089', N'QB', N'QB', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:04:28.7709948+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-07ae-7dfa-8e9f-b22ccd7ec0e2', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'277d9a66-d80d-496a-9a27-6e24820d188a', N'TM', N'TM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:12:07.2420779+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03869-e7a1-7b73-81f3-2c0bde4f4ab5', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'b8a7c84f-e281-42e2-99bf-6fefe0ea8c60', N'XS', N'XS', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:16:28.6867540+00:00' AS DateTimeOffset), N'sysadmin', CAST(N'2026-11-23T07:20:21.2641872+00:00' AS DateTimeOffset), N'sysadmin', 1, N'01a03864-3d8b-7f03-a5e4-45c1054fa9e9', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'9e877612-6d31-406e-b92b-70e7201a93de', N'IS', N'IS', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:54:58.9757624+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03866-992f-7a87-813d-3edd471bab9e', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'3fb767d2-3c6e-4e40-939f-731ea8ec8eea', N'ZS', N'ZS', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:19:13.8563912+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-507c-78a2-96f5-02896da110a0', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'a8cdbafa-836a-4d05-823c-77f3a36755a4', N'XM', N'XM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:15:25.5035639+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03869-8a98-7a80-8161-eb272676a19f', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'3d2c1aad-1602-461e-af43-7a8608ea756f', N'HZ', N'HZ', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:53:01.3459590+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03869-8a98-7a80-8161-eb272676a19f', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'dcce0d79-2ca5-4bfd-9d6a-80516f097c5e', N'RZ', N'RZ', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:08:25.9980842+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03866-5276-71c3-a0f9-28fac9732d6d', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'6e29ace0-0d27-4f38-bbb7-860a7dc59413', N'GK', N'GK', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:46:07.6384102+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03863-f1d0-781b-a90d-7ee8edaf70f7', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'8bdaf3b7-7d95-4ced-af6d-899f7c7272d6', N'QG', N'QG', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:04:45.3342423+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-07ae-7dfa-8e9f-b22ccd7ec0e2', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'4093a10f-5a56-4ef0-880e-8bb9209af937', N'GV', N'GV', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:47:07.2270524+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03863-f1d0-781b-a90d-7ee8edaf70f7', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'6433c76c-a777-49e9-b4ae-91f49db8780a', N'NM', N'NM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:02:03.9986595+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-ee14-7a26-9f99-5a02a8dd5088', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'77b45593-002e-415e-a0e7-a45ea98bde81', N'GZ', N'GZ', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:47:20.4277602+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03863-f1d0-781b-a90d-7ee8edaf70f7', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'b62f2514-4d75-4527-808b-a6b6c52ac7d1', N'RV', N'RV', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:08:07.5549791+00:00' AS DateTimeOffset), N'sysadmin', CAST(N'2026-11-23T07:08:46.8059756+00:00' AS DateTimeOffset), N'sysadmin', 1, N'01a03866-5276-71c3-a0f9-28fac9732d6d', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'13e51317-388a-4a5f-a55f-a74e9897e614', N'RB', N'RB', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:06:49.8919438+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03866-5276-71c3-a0f9-28fac9732d6d', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'e32e0732-f6ef-446d-b651-acc8b65c36a9', N'KB', N'KB', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:56:46.6191691+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a0386a-2379-74cd-adb9-437a9349baa1', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'd4213d2f-e31b-4789-80f2-afb04e41c609', N'TV', N'TV', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:13:15.9621830+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03869-e7a1-7b73-81f3-2c0bde4f4ab5', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'2bdc0844-98dd-4b59-bfeb-b0d6eb362c97', N'TZ', N'TZ', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:13:34.3905597+00:00' AS DateTimeOffset), N'sysadmin', CAST(N'2026-11-23T07:20:27.5514048+00:00' AS DateTimeOffset), N'sysadmin', 1, N'01a03868-6840-78d5-b513-15b868563238', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'a20a0299-0af6-441e-b06d-bb211e3badbb', N'GM', N'GM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:46:23.5940642+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03863-f1d0-781b-a90d-7ee8edaf70f7', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'b5102588-ca92-4aa7-83e8-bc100f24d998', N'IV', N'IV', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:55:18.8471863+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03866-992f-7a87-813d-3edd471bab9e', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'c203bf4a-52c5-4d69-a9bb-c1e2e118f594', N'AM', N'AM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:39:45.6105012+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-ee14-7a26-9f99-5a02a8dd5088', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'f1fdcaa2-6672-4ed3-b655-c336f3882679', N'NV', N'NV', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:03:37.8657098+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-ee14-7a26-9f99-5a02a8dd5088', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'506ac6cc-a7e2-4978-8741-c7ecaf510bd6', N'DM', N'DM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:42:15.2706519+00:00' AS DateTimeOffset), N'sysadmin', CAST(N'2026-11-23T06:43:19.5631811+00:00' AS DateTimeOffset), N'sysadmin', 1, N'01a03864-c830-7460-a3eb-94d9632036d6', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'0b3a0050-1fed-451a-94b0-caefc5f48a0f', N'TS', N'TS', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:12:39.8536072+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03869-e7a1-7b73-81f3-2c0bde4f4ab5', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'b753a4a5-186c-4e08-b0b4-ce545054a015', N'HR', N'HR', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:51:07.1311554+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03869-8a98-7a80-8161-eb272676a19f', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'929d95ad-ad6b-4ce7-8fab-d09b5c282d5f', N'DK', N'DK', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:41:53.4853483+00:00' AS DateTimeOffset), N'sysadmin', CAST(N'2026-11-23T06:43:13.3987397+00:00' AS DateTimeOffset), N'sysadmin', 1, N'01a03864-c830-7460-a3eb-94d9632036d6', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'ed92f0d3-ce3d-4a1a-a981-d2b468c31b59', N'DB', N'DB', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:41:26.8632821+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03864-c830-7460-a3eb-94d9632036d6', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'14fe64fc-ffdd-4b72-a737-d9adba70177b', N'KK', N'KK', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:57:14.8913845+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a0386a-2379-74cd-adb9-437a9349baa1', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'c6b2eece-2cf4-4c69-afb4-e15aa062a62d', N'HS', N'HS', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:51:48.9811610+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03869-8a98-7a80-8161-eb272676a19f', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'72810fbd-9ac0-4734-9ebd-e21834fa4f25', N'GS', N'GS', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:46:40.1814861+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03863-f1d0-781b-a90d-7ee8edaf70f7', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'5c87bfac-72b4-4b98-b661-e800b181f767', N'BM', N'BM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:40:45.3220747+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a0386a-2379-74cd-adb9-437a9349baa1', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'6702724c-6d03-4326-8eaf-ef32f7687a2d', N'HB', N'HB', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:48:21.5965127+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03869-8a98-7a80-8161-eb272676a19f', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'7004d032-eafc-465b-923a-efcbb408b833', N'KS', N'KS', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:59:06.9385658+00:00' AS DateTimeOffset), N'sysadmin', CAST(N'2026-11-23T07:02:43.6904539+00:00' AS DateTimeOffset), N'sysadmin', 1, N'01a03868-a84e-72f4-9647-037a2937bfdd', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'3a68b490-d87d-402f-8097-f01827cc75a1', N'QM', N'QM', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:05:16.1126843+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-07ae-7dfa-8e9f-b22ccd7ec0e2', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'aeadd837-e3be-42d4-b8e3-f3ec20fdbf01', N'IZ', N'IZ', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:55:31.2785042+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03866-992f-7a87-813d-3edd471bab9e', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'acb12d4b-7d60-44ff-89e4-f7dfb44dc2e2', N'ZV', N'ZV', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:19:34.6813229+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03865-507c-78a2-96f5-02896da110a0', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'c9b620b9-7a9a-49fe-95bf-fb32731ef960', N'RS', N'RS', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T07:07:42.9548689+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03866-5276-71c3-a0f9-28fac9732d6d', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategories] ([Id], [Code], [Name], [Description], [DefaultConfidentiality], [RegulationTags], [DisplayOrder], [IsActive], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy], [EncryptAtRest], [OwnerTenantLabId], [Scope], [StorageCategory], [StorageFolder], [TamperVerification], [WatermarkOnDownload]) VALUES (N'b4f30e48-9b12-4310-b5ab-fec8e96e2526', N'HK', N'HK', NULL, N'Normal', NULL, 0, 1, CAST(N'2026-11-23T06:49:51.1792932+00:00' AS DateTimeOffset), N'sysadmin', NULL, NULL, 1, N'01a03869-8a98-7a80-8161-eb272676a19f', N'Lab', NULL, NULL, 1, 0)
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'6010d161-caf1-4c5c-afa0-00daa824d7d8', N'HB', N'01a03869-8a98-7a80-8161-eb272676a19f', CAST(N'2026-11-23T06:48:21.5949345+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'26622e1e-2913-4d7f-b76c-0177837170bf', N'HR', N'01a03863-97b6-76fa-805e-22b2694ef791', CAST(N'2026-11-23T06:51:07.1283044+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'c738a249-5824-4530-b1a3-020f40f630c0', N'XS', N'01a03864-3d8b-7f03-a5e4-45c1054fa9e9', CAST(N'2026-11-23T07:16:28.7326814+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'1ab1132d-4bac-4d6a-ad9c-0287f715de06', N'HS', N'01a03869-8a98-7a80-8161-eb272676a19f', CAST(N'2026-11-23T06:51:48.9792772+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'5e5a8e59-c371-4619-a753-02c96f506bf6', N'ZK', N'01a03865-507c-78a2-96f5-02896da110a0', CAST(N'2026-11-23T07:18:30.3437315+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'cf2fb98f-c538-42c7-a31f-0358b6604fbd', N'HR', N'01a03869-8a98-7a80-8161-eb272676a19f', CAST(N'2026-11-23T06:51:07.1283044+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'ec3a8abb-398a-4b26-88f6-05088b79c70b', N'AM', N'01a03865-ee14-7a26-9f99-5a02a8dd5088', CAST(N'2026-11-23T06:39:45.5741078+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'8e043c51-4442-471c-9568-0610c9279334', N'HK', N'01a03863-97b6-76fa-805e-22b2694ef791', CAST(N'2026-11-23T06:49:51.1775842+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'd62b8629-de05-4073-a5ce-07394f94cea1', N'HK', N'01a03869-8a98-7a80-8161-eb272676a19f', CAST(N'2026-11-23T06:49:51.1775842+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'94cecb7f-a2f3-46f7-9087-078517e05369', N'HS', N'01a0386c-6516-7247-b1d7-064d38cfaa84', CAST(N'2026-11-23T06:51:48.9792772+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'f870fadf-b918-4586-862e-0800f46378c5', N'HK', N'01a0386c-6516-7247-b1d7-064d38cfaa84', CAST(N'2026-11-23T06:49:51.1775842+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'37225a7b-986a-4f5f-a1a8-08d3cc5e7be4', N'HV', N'01a03863-97b6-76fa-805e-22b2694ef791', CAST(N'2026-11-23T06:52:17.7540077+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'82f3e576-bb87-4cde-8d3c-0bed5e0e63e2', N'KB', N'01a03865-ac91-7c59-8340-0d175043b426', CAST(N'2026-11-23T06:56:46.6170598+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'0d4b3fd7-4f84-424f-9336-0df5dadbe9ce', N'TV', N'01a03864-80e9-7e8f-936e-abdcc56ab3a0', CAST(N'2026-11-23T07:13:15.9604288+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'68961af8-2208-4af2-9bd5-0e50060e2840', N'HR', N'01a0386a-d1a6-7c58-be49-afc5935b2f57', CAST(N'2026-11-23T06:51:07.1283044+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'da3fbd5e-6bea-4598-b155-105e2405dfe0', N'BM', N'01a0386a-2379-74cd-adb9-437a9349baa1', CAST(N'2026-11-23T06:40:45.3205442+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'f17b7613-ec8a-44fe-8374-10939d37f61f', N'KQ', N'01a03865-ac91-7c59-8340-0d175043b426', CAST(N'2026-11-23T06:58:16.2491077+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'ba588d37-9365-4187-9759-10d7bf01ff21', N'XM', N'01a0386c-6516-7247-b1d7-064d38cfaa84', CAST(N'2026-11-23T07:15:25.5018801+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'bfc14353-5e52-4c7d-b305-112e73237edd', N'XB', N'01a03864-3d8b-7f03-a5e4-45c1054fa9e9', CAST(N'2026-11-23T07:14:11.9054941+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'104c6e59-da20-4ee5-ae27-118dcf47308a', N'ZB', N'01a03865-507c-78a2-96f5-02896da110a0', CAST(N'2026-11-23T07:17:52.1121936+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'21b932b1-d944-4b3d-a1e0-129b8dee0574', N'NM', N'01a03865-ee14-7a26-9f99-5a02a8dd5088', CAST(N'2026-11-23T07:02:03.9973225+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'025ddcc3-ad95-4746-a1c7-13f71427c445', N'HZ', N'01a03867-63ed-7f7c-8951-51d1d4e333b4', CAST(N'2026-11-23T06:53:01.3421051+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'6b5eb89d-95d1-4ede-95f3-1579fc0431ab', N'BM', N'01a03868-a84e-72f4-9647-037a2937bfdd', CAST(N'2026-11-23T06:40:45.3205442+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'9306c1b8-778f-41ce-bc5a-16b26c767204', N'TK', N'01a03864-80e9-7e8f-936e-abdcc56ab3a0', CAST(N'2026-11-23T07:10:15.9671775+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'35d7cab1-2ae0-447c-8b12-1785a2dbb9fd', N'ENVT', N'01a03869-8a98-7a80-8161-eb272676a19f', CAST(N'2026-11-17T06:58:28.6499742+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'5b28d756-2675-4062-9398-180462f29b82', N'RV', N'01a03866-5276-71c3-a0f9-28fac9732d6d', CAST(N'2026-11-23T07:08:07.5769367+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'2b5bd7ed-acbf-424e-b4ec-187b0fa02bf5', N'XV', N'01a03864-3d8b-7f03-a5e4-45c1054fa9e9', CAST(N'2026-11-23T07:16:49.9817890+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'352a168a-aed6-4c9c-872f-1a21b6e54ff6', N'KS', N'01a03868-a84e-72f4-9647-037a2937bfdd', CAST(N'2026-11-23T06:59:06.9631252+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'ec97fe98-48e9-4508-9f40-1aa4d64dd418', N'QZ', N'01a03865-07ae-7dfa-8e9f-b22ccd7ec0e2', CAST(N'2026-11-23T07:05:54.9689257+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'd7100cd2-d9e5-4222-acb8-1bfe376222e3', N'KR', N'01a0386a-2379-74cd-adb9-437a9349baa1', CAST(N'2026-11-23T06:58:40.5480946+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'9f17cd12-8e58-4a66-b705-210c2b557c04', N'HK', N'01a0386a-d1a6-7c58-be49-afc5935b2f57', CAST(N'2026-11-23T06:49:51.1775842+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'62a6d30b-8adc-4ceb-886d-25ffed48a1c9', N'NK', N'01a03865-ee14-7a26-9f99-5a02a8dd5088', CAST(N'2026-11-23T07:01:41.3779745+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'5e7119ff-43e5-45b5-9033-2c505215805d', N'IB', N'01a03866-992f-7a87-813d-3edd471bab9e', CAST(N'2026-11-23T06:53:46.9665529+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'37d7a2c6-1e31-4a42-ad39-2c935bf2c18b', N'TM', N'01a03869-e7a1-7b73-81f3-2c0bde4f4ab5', CAST(N'2026-11-23T07:12:07.2397940+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'770b5487-4e7e-4a71-a131-2f4177e3d0c3', N'HF', N'01a03869-8a98-7a80-8161-eb272676a19f', CAST(N'2026-11-23T06:49:18.8989470+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'174ceb5f-264f-4fda-bb8d-315b0f5bc5c1', N'QG', N'01a03865-07ae-7dfa-8e9f-b22ccd7ec0e2', CAST(N'2026-11-23T07:04:45.3321278+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'9acfcc72-0f28-4f3f-a7b2-31892ad35440', N'QK', N'01a03865-07ae-7dfa-8e9f-b22ccd7ec0e2', CAST(N'2026-11-23T07:05:00.7418215+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'fa51de8d-7699-4bf9-9804-31eacd637efc', N'TB', N'01a03864-80e9-7e8f-936e-abdcc56ab3a0', CAST(N'2026-11-23T07:11:45.9685936+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'd6b1026e-3be4-4ace-b67e-32043a79dc42', N'TV', N'01a03869-e7a1-7b73-81f3-2c0bde4f4ab5', CAST(N'2026-11-23T07:13:15.9604288+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'32016767-c45a-40e2-b4da-32b72df0fcfa', N'TB', N'01a03869-e7a1-7b73-81f3-2c0bde4f4ab5', CAST(N'2026-11-23T07:11:45.9685936+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'a81e84ec-11f3-41fb-b0e8-32bf236f7c88', N'KK', N'01a0386a-2379-74cd-adb9-437a9349baa1', CAST(N'2026-11-23T06:57:14.8898481+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'bcf64cbd-8a30-462b-ad41-34095241bc61', N'HV', N'01a0386c-6516-7247-b1d7-064d38cfaa84', CAST(N'2026-11-23T06:52:17.7540077+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'df498d04-e28e-4bac-9fd2-34c77ebe2d0d', N'KZ', N'01a0386a-2379-74cd-adb9-437a9349baa1', CAST(N'2026-11-23T07:00:12.9406487+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'ac2de74a-0ae6-4f9f-ae0a-3564b0919291', N'KR', N'01a03865-ac91-7c59-8340-0d175043b426', CAST(N'2026-11-23T06:58:40.5480946+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'439c8a18-b8a0-411a-8803-3566958955eb', N'DK', N'01a03864-c830-7460-a3eb-94d9632036d6', CAST(N'2026-11-23T06:41:53.5459137+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'5c84aa97-879a-4247-bf7b-36365607fdb5', N'RK', N'01a03866-5276-71c3-a0f9-28fac9732d6d', CAST(N'2026-11-23T07:07:05.7684618+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'c7328b4c-9b07-4b75-b003-36702cd12528', N'HZ', N'01a03863-97b6-76fa-805e-22b2694ef791', CAST(N'2026-11-23T06:53:01.3421051+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'7c6bb8f5-66f4-4f1b-ac5f-37448f80a34f', N'BT', N'01a03869-e7a1-7b73-81f3-2c0bde4f4ab5', CAST(N'2026-11-23T07:09:45.7692960+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'4c011601-10c9-4cad-9694-38a72007c4d3', N'MULTI', N'01a03863-97b6-76fa-805e-22b2694ef791', CAST(N'2026-11-23T06:19:04.1939750+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'df017169-3ca0-40f2-a279-3975f2b6877a', N'KQ', N'01a03868-a84e-72f4-9647-037a2937bfdd', CAST(N'2026-11-23T06:58:16.2491077+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'f44a9155-a7af-4795-80a7-3c576629dfcc', N'KS', N'01a0386a-2379-74cd-adb9-437a9349baa1', CAST(N'2026-11-23T06:59:06.9631252+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'237767e5-493e-4a1e-a1b2-3f5c7ffffe65', N'HB', N'01a03867-63ed-7f7c-8951-51d1d4e333b4', CAST(N'2026-11-23T06:48:21.5949345+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'e88d8a61-c6c1-4097-990d-40f003d6b510', N'KZ', N'01a03868-a84e-72f4-9647-037a2937bfdd', CAST(N'2026-11-23T07:00:12.9406487+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'e839ebe5-ee11-42a7-8085-430283d1e2e9', N'TK', N'01a03869-e7a1-7b73-81f3-2c0bde4f4ab5', CAST(N'2026-11-23T07:10:15.9671775+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'4fbcbda5-30bf-4c9f-a951-435730782a73', N'KR', N'01a03868-a84e-72f4-9647-037a2937bfdd', CAST(N'2026-11-23T06:58:40.5480946+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'3be38be8-4c09-4076-b684-457cee392f80', N'QS', N'01a03865-07ae-7dfa-8e9f-b22ccd7ec0e2', CAST(N'2026-11-23T07:05:37.9989335+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'e997bf07-0b8f-4b6d-b9d0-477a2f3c98aa', N'HM', N'01a03863-97b6-76fa-805e-22b2694ef791', CAST(N'2026-11-23T06:50:34.0469948+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'd3a662f1-e894-4af2-a238-4f8782bb4ae9', N'MULTI', N'01a03869-8a98-7a80-8161-eb272676a19f', CAST(N'2026-11-23T06:19:04.1939750+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'9c268e18-c0bb-4e67-8e19-4fb8c3383f6d', N'HZ', N'01a0386c-6516-7247-b1d7-064d38cfaa84', CAST(N'2026-11-23T06:53:01.3421051+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'823512db-f9d8-445d-862c-4fcb0e6e7436', N'ZS', N'01a03865-507c-78a2-96f5-02896da110a0', CAST(N'2026-11-23T07:19:13.8549056+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'33d638e4-b776-4b7c-9c5f-51aa214c16ab', N'KK', N'01a03868-a84e-72f4-9647-037a2937bfdd', CAST(N'2026-11-23T06:57:14.8898481+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'6ab3f16a-5114-4513-afb6-56cfedeb8d40', N'GZ', N'01a03863-f1d0-781b-a90d-7ee8edaf70f7', CAST(N'2026-11-23T06:47:20.4252334+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'c8c5d17c-e52d-4943-a6df-5a71285d69b8', N'TZ', N'01a03868-6840-78d5-b513-15b868563238', CAST(N'2026-11-23T07:13:34.4267955+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'8179949e-df69-42f2-996e-5c23b4cf0b6d', N'HM', N'01a03867-63ed-7f7c-8951-51d1d4e333b4', CAST(N'2026-11-23T06:50:34.0469948+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'2bf9fcb4-20bf-4de8-8495-63620fe2f681', N'ZV', N'01a03865-507c-78a2-96f5-02896da110a0', CAST(N'2026-11-23T07:19:34.6798017+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'f84be0b7-14fb-426b-8952-63e7d9adc043', N'HB', N'01a0386a-d1a6-7c58-be49-afc5935b2f57', CAST(N'2026-11-23T06:48:21.5949345+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'98dc45d3-5fab-47e7-a974-66acc2217819', N'NZ', N'01a03865-ee14-7a26-9f99-5a02a8dd5088', CAST(N'2026-11-23T07:03:50.8073538+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'9ebf0b40-400f-4a1b-a58f-670ef28495d3', N'KS', N'01a03865-ac91-7c59-8340-0d175043b426', CAST(N'2026-11-23T06:59:06.9631252+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'89a04c7c-87a7-40f1-bffe-6cd0431b79f8', N'TK', N'01a03868-6840-78d5-b513-15b868563238', CAST(N'2026-11-23T07:10:15.9671775+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'6d783b14-6cd3-42ec-a0da-7201a4d182bf', N'HV', N'01a03867-63ed-7f7c-8951-51d1d4e333b4', CAST(N'2026-11-23T06:52:17.7540077+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'30f1fea7-6311-4641-bccf-725e904fe06c', N'GB', N'01a03863-f1d0-781b-a90d-7ee8edaf70f7', CAST(N'2026-11-23T06:45:50.2738822+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'eb916ecf-1219-4f52-9cde-74717cf99c9b', N'UITEST', N'01a03863-97b6-76fa-805e-22b2694ef791', CAST(N'2026-11-17T06:19:22.8773502+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'71d5a318-54ae-424c-b03d-74eccf086b7e', N'QM', N'01a03865-07ae-7dfa-8e9f-b22ccd7ec0e2', CAST(N'2026-11-23T07:05:16.1113522+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'eb6b2dfc-e32b-41ef-a870-754a4d8f4fd7', N'HR', N'01a0386c-6516-7247-b1d7-064d38cfaa84', CAST(N'2026-11-23T06:51:07.1283044+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'421cb40b-9b33-4f64-8b4d-76a824ae1905', N'XM', N'01a03864-3d8b-7f03-a5e4-45c1054fa9e9', CAST(N'2026-11-23T07:15:25.5018801+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'74ec43f1-c057-4c11-af1b-772ba930484b', N'KK', N'01a03865-ac91-7c59-8340-0d175043b426', CAST(N'2026-11-23T06:57:14.8898481+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'32f31b20-f75a-41b7-b596-7763098f168d', N'KM', N'01a03865-ac91-7c59-8340-0d175043b426', CAST(N'2026-11-23T06:57:46.7443968+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'231f614e-2549-438f-b280-7a0b31538dda', N'TB', N'01a03868-6840-78d5-b513-15b868563238', CAST(N'2026-11-23T07:11:45.9685936+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'0e05e806-ab3e-4516-9f88-7b142fea9b0d', N'HM', N'01a0386c-6516-7247-b1d7-064d38cfaa84', CAST(N'2026-11-23T06:50:34.0469948+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'db71fcbb-1411-48e8-9a92-7b317018a165', N'ZM', N'01a03865-507c-78a2-96f5-02896da110a0', CAST(N'2026-11-23T07:18:49.3591886+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'ed15ec81-e779-4e84-8ab2-7db50c8469f6', N'XZ', N'01a03864-3d8b-7f03-a5e4-45c1054fa9e9', CAST(N'2026-11-23T07:17:04.8778892+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'c00ea545-4e47-49d8-994d-7de42ceba5a0', N'XM', N'01a03867-63ed-7f7c-8951-51d1d4e333b4', CAST(N'2026-11-23T07:15:25.5018801+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'8fecf818-a0bf-4a55-a6d9-7e386778903a', N'TM', N'01a03868-6840-78d5-b513-15b868563238', CAST(N'2026-11-23T07:12:07.2397940+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'67647cbb-710d-4e0b-904d-7e9308a3a030', N'ME01_LABT', N'01a03863-97b6-76fa-805e-22b2694ef791', CAST(N'2026-11-17T06:59:04.2970710+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'be803305-84ef-4a06-a3f2-7f8bd7e2bd38', N'TS', N'01a03864-80e9-7e8f-936e-abdcc56ab3a0', CAST(N'2026-11-23T07:12:39.8519302+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'911da911-61ce-4bbd-aa8f-7fc44c2d7c52', N'HK', N'01a03867-63ed-7f7c-8951-51d1d4e333b4', CAST(N'2026-11-23T06:49:51.1775842+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'4700fbb1-40ab-4d8c-8136-828e88851da4', N'HF', N'01a0386a-d1a6-7c58-be49-afc5935b2f57', CAST(N'2026-11-23T06:49:18.8989470+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'ed012cd8-a869-4c41-b02c-83efd1c52999', N'XK', N'01a03864-3d8b-7f03-a5e4-45c1054fa9e9', CAST(N'2026-11-23T07:14:27.1594326+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'9b0703f3-91ea-4fbe-80fa-85042d3bcb4f', N'KB', N'01a03868-a84e-72f4-9647-037a2937bfdd', CAST(N'2026-11-23T06:56:46.6170598+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'7e4b8dee-d837-4947-860d-877f17c924a9', N'HS', N'01a0386a-d1a6-7c58-be49-afc5935b2f57', CAST(N'2026-11-23T06:51:48.9792772+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'a62f16fb-bc21-4996-99a8-8eff085c87ee', N'ZG', N'01a03865-507c-78a2-96f5-02896da110a0', CAST(N'2026-11-23T07:18:10.3897736+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'91375d94-2a83-4223-8b8b-92b083b43fc3', N'IZ', N'01a03866-992f-7a87-813d-3edd471bab9e', CAST(N'2026-11-23T06:55:31.2768601+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'ac5eb13d-c541-4afc-b3df-935fa35c982a', N'TV', N'01a03868-6840-78d5-b513-15b868563238', CAST(N'2026-11-23T07:13:15.9604288+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'ee7183f6-c4f9-4a28-8f44-940ba2bf76dc', N'BM', N'01a03865-ac91-7c59-8340-0d175043b426', CAST(N'2026-11-23T06:40:45.3205442+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'9483f21b-1ef4-47c2-98eb-9531424b5e3c', N'BT', N'01a03864-80e9-7e8f-936e-abdcc56ab3a0', CAST(N'2026-11-23T07:09:45.7692960+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'e3f1bbfc-8bec-4626-97ed-972e1561fb10', N'TZ', N'01a03869-e7a1-7b73-81f3-2c0bde4f4ab5', CAST(N'2026-11-23T07:13:34.4267955+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'ad52dfc4-bdf7-4a53-afd2-9832031a2b75', N'KM', N'01a03868-a84e-72f4-9647-037a2937bfdd', CAST(N'2026-11-23T06:57:46.7443968+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'8ee999a0-ae28-4a84-8c8f-99fdfc2a77b9', N'IK', N'01a03866-992f-7a87-813d-3edd471bab9e', CAST(N'2026-11-23T06:54:10.6093721+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'4ab38b01-c074-4716-b243-9a246ac452ca', N'XM', N'01a03863-97b6-76fa-805e-22b2694ef791', CAST(N'2026-11-23T07:15:25.5018801+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'1b1f952a-11f3-46a9-a19e-9ab62d8d6f39', N'HB', N'01a03863-97b6-76fa-805e-22b2694ef791', CAST(N'2026-11-23T06:48:21.5949345+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'1ca9898c-5a83-4611-b2ec-9afe07f1f73b', N'RB', N'01a03866-5276-71c3-a0f9-28fac9732d6d', CAST(N'2026-11-23T07:06:49.8899730+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'73397d62-cd40-4a4d-8102-9d8ab7f81d65', N'HF', N'01a03867-63ed-7f7c-8951-51d1d4e333b4', CAST(N'2026-11-23T06:49:18.8989470+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'8859fbd7-5095-4d9e-9402-9ed393378528', N'HB', N'01a0386c-6516-7247-b1d7-064d38cfaa84', CAST(N'2026-11-23T06:48:21.5949345+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'42c478ca-d3f7-4e64-ba3f-a2130ac612d5', N'HZ', N'01a0386a-d1a6-7c58-be49-afc5935b2f57', CAST(N'2026-11-23T06:53:01.3421051+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'903f8385-69bc-41a0-bca8-a382a629ffef', N'TS', N'01a03868-6840-78d5-b513-15b868563238', CAST(N'2026-11-23T07:12:39.8519302+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'1adba259-5285-4332-82b0-a3a12ff863ad', N'GV', N'01a03863-f1d0-781b-a90d-7ee8edaf70f7', CAST(N'2026-11-23T06:47:07.2246257+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'd7d107d8-4cf1-4090-bb2c-a507e630d7f1', N'KV', N'01a0386a-2379-74cd-adb9-437a9349baa1', CAST(N'2026-11-23T06:59:54.9540586+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'9e9f1636-df1b-4c5f-8d48-a947af47e9d1', N'NS', N'01a03865-ee14-7a26-9f99-5a02a8dd5088', CAST(N'2026-11-23T07:02:24.7729372+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'ef238539-47e7-48b2-844f-a9869dda89ba', N'IM', N'01a03866-992f-7a87-813d-3edd471bab9e', CAST(N'2026-11-23T06:54:39.6417981+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'970d5aca-2d84-411d-a2d0-aa9f665c68fc', N'RS', N'01a03866-5276-71c3-a0f9-28fac9732d6d', CAST(N'2026-11-23T07:07:42.9531808+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'422d7c2f-0021-42e5-b68b-ac04393c0935', N'GM', N'01a03863-f1d0-781b-a90d-7ee8edaf70f7', CAST(N'2026-11-23T06:46:23.5928514+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'bdc10900-2313-4d09-8472-ad33ea7a80b2', N'ZZ', N'01a03865-507c-78a2-96f5-02896da110a0', CAST(N'2026-11-23T07:19:44.6208481+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'c0f0fa0b-ddf9-4eea-b25f-ad6be2f9d55f', N'UITEST', N'01a03869-8a98-7a80-8161-eb272676a19f', CAST(N'2026-11-17T06:19:22.8773502+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'19111a20-efcf-4b19-8ced-ae1c7ee65762', N'DB', N'01a03864-c830-7460-a3eb-94d9632036d6', CAST(N'2026-11-23T06:41:26.8614881+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'91264f65-0779-4f79-9fbb-b57a136d3527', N'KQ', N'01a0386a-2379-74cd-adb9-437a9349baa1', CAST(N'2026-11-23T06:58:16.2491077+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'9f942e0f-45cb-4bbe-8807-b5a95d3ba41e', N'NV', N'01a03865-ee14-7a26-9f99-5a02a8dd5088', CAST(N'2026-11-23T07:03:37.8640871+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'5694dd18-95b4-47d0-b4a8-b86d3433ee12', N'TM', N'01a03864-80e9-7e8f-936e-abdcc56ab3a0', CAST(N'2026-11-23T07:12:07.2397940+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'5f917d9d-d840-40be-9f8d-b87e85861456', N'DS', N'01a03864-c830-7460-a3eb-94d9632036d6', CAST(N'2026-11-23T06:42:48.2797715+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'96d42e53-b134-4f5c-ba91-be15b4e102f7', N'TZ', N'01a03864-80e9-7e8f-936e-abdcc56ab3a0', CAST(N'2026-11-23T07:13:34.4267955+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'891441c6-aaf0-4823-90f4-c113c551fd2e', N'XM', N'01a03869-8a98-7a80-8161-eb272676a19f', CAST(N'2026-11-23T07:15:25.5018801+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'956dbca5-b754-4e27-aed7-c1ab8e8772ae', N'DM', N'01a03864-c830-7460-a3eb-94d9632036d6', CAST(N'2026-11-23T06:42:15.3160128+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'c67b6ea2-4557-441d-87ae-c2c45b655e70', N'GS', N'01a03863-f1d0-781b-a90d-7ee8edaf70f7', CAST(N'2026-11-23T06:46:40.1795965+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'525ff1b0-eeb6-446d-91be-c7299d9b52cb', N'DV', N'01a03864-c830-7460-a3eb-94d9632036d6', CAST(N'2026-11-23T06:43:58.8548579+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'0562abeb-f26b-42fb-9c22-c771a822b4b6', N'DZ', N'01a03864-c830-7460-a3eb-94d9632036d6', CAST(N'2026-11-23T06:44:25.5638994+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'c0d7f734-d995-429c-85cd-cbff150250a7', N'HF', N'01a03863-97b6-76fa-805e-22b2694ef791', CAST(N'2026-11-23T06:49:18.8989470+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'27f05647-9610-4221-8d52-d0035f186d7c', N'HZ', N'01a03869-8a98-7a80-8161-eb272676a19f', CAST(N'2026-11-23T06:53:01.3421051+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'61abc964-0c93-41c7-a07e-d1c5720395c6', N'HS', N'01a03867-63ed-7f7c-8951-51d1d4e333b4', CAST(N'2026-11-23T06:51:48.9792772+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'750de235-66cf-4e3e-8083-d238c39deeeb', N'HV', N'01a0386a-d1a6-7c58-be49-afc5935b2f57', CAST(N'2026-11-23T06:52:17.7540077+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'08ff9bac-0f0d-4aaa-91d1-d25cdc7be3b1', N'KV', N'01a03868-a84e-72f4-9647-037a2937bfdd', CAST(N'2026-11-23T06:59:54.9540586+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'954336d1-5e8e-4d74-b3d2-d3a35de574c9', N'NB', N'01a03865-ee14-7a26-9f99-5a02a8dd5088', CAST(N'2026-11-23T07:01:20.2847969+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'ba866fcd-8917-4646-b65c-d70aaa13d98e', N'HS', N'01a03863-97b6-76fa-805e-22b2694ef791', CAST(N'2026-11-23T06:51:48.9792772+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'd6bc9c34-1c6e-44f1-bce9-dc067d1fa9bc', N'KM', N'01a0386a-2379-74cd-adb9-437a9349baa1', CAST(N'2026-11-23T06:57:46.7443968+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'cd899b26-bfed-4744-91a2-dce4c7135943', N'HM', N'01a0386a-d1a6-7c58-be49-afc5935b2f57', CAST(N'2026-11-23T06:50:34.0469948+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'92ef37b7-4e07-44ef-a99e-df327280b858', N'KV', N'01a03865-ac91-7c59-8340-0d175043b426', CAST(N'2026-11-23T06:59:54.9540586+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'd1147682-7553-4400-804b-df464380da1e', N'XM', N'01a0386a-d1a6-7c58-be49-afc5935b2f57', CAST(N'2026-11-23T07:15:25.5018801+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'403e1342-f30f-42d8-a702-e0c471bc1477', N'RZ', N'01a03866-5276-71c3-a0f9-28fac9732d6d', CAST(N'2026-11-23T07:08:25.9957350+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'42e552f7-e773-4f7e-adf8-e2af671ead43', N'HM', N'01a03869-8a98-7a80-8161-eb272676a19f', CAST(N'2026-11-23T06:50:34.0469948+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'bf0dd69a-2854-4bda-8bd2-e3bbc735bae1', N'KZ', N'01a03865-ac91-7c59-8340-0d175043b426', CAST(N'2026-11-23T07:00:12.9406487+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'8fe9821d-1c8c-4af1-b6eb-e5a6bd33c58b', N'GK', N'01a03863-f1d0-781b-a90d-7ee8edaf70f7', CAST(N'2026-11-23T06:46:07.6369952+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'9de0a44e-17af-4e86-bb45-ec475c5428df', N'IV', N'01a03866-992f-7a87-813d-3edd471bab9e', CAST(N'2026-11-23T06:55:18.8456887+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'886190d6-fd9e-48be-bc51-ed9da469b049', N'HF', N'01a0386c-6516-7247-b1d7-064d38cfaa84', CAST(N'2026-11-23T06:49:18.8989470+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'8345c689-299e-49bf-84d9-ee7182c4007d', N'IS', N'01a03866-992f-7a87-813d-3edd471bab9e', CAST(N'2026-11-23T06:54:58.9742511+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'c8a4892d-4691-4b6e-85ef-ef9713862112', N'QB', N'01a03865-07ae-7dfa-8e9f-b22ccd7ec0e2', CAST(N'2026-11-23T07:04:28.7684093+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'a7ed119f-3327-49dc-922a-f05d415358ed', N'RM', N'01a03866-5276-71c3-a0f9-28fac9732d6d', CAST(N'2026-11-23T07:07:24.2259370+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'e67fbcc5-4c07-4a63-afed-f42b4ce6ef2b', N'TS', N'01a03869-e7a1-7b73-81f3-2c0bde4f4ab5', CAST(N'2026-11-23T07:12:39.8519302+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'9f113157-676f-4268-bb25-f9f7e141a236', N'HV', N'01a03869-8a98-7a80-8161-eb272676a19f', CAST(N'2026-11-23T06:52:17.7540077+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'b0c7127f-cea0-4edc-b7c6-fab9814ebf78', N'KB', N'01a0386a-2379-74cd-adb9-437a9349baa1', CAST(N'2026-11-23T06:56:46.6170598+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'26f1a8ba-3809-4607-a35e-fbe46cde7b24', N'HR', N'01a03867-63ed-7f7c-8951-51d1d4e333b4', CAST(N'2026-11-23T06:51:07.1283044+00:00' AS DateTimeOffset), N'sysadmin')
GO
INSERT [core].[ReportCategoryLabAssignments] ([Id], [CategoryCode], [TenantLabId], [CreatedAt], [CreatedByName]) VALUES (N'f2c3a729-ec8a-4ed2-b3f2-fbe83ff9da89', N'BT', N'01a03868-6840-78d5-b513-15b868563238', CAST(N'2026-11-23T07:09:45.7692960+00:00' AS DateTimeOffset), N'sysadmin')
GO
