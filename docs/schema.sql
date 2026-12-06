CREATE TABLE IF NOT EXISTS __ef_migrations (
    migration_id character varying(150) NOT NULL,
    product_version character varying(32) NOT NULL,
    CONSTRAINT pk___ef_migrations PRIMARY KEY (migration_id)
);

START TRANSACTION;
CREATE TABLE audit_logs (
    id uuid NOT NULL,
    at timestamp with time zone NOT NULL,
    user_id uuid,
    terminal_id uuid,
    action character varying(100) NOT NULL,
    entity_type character varying(100),
    entity_id uuid,
    details_json jsonb,
    CONSTRAINT pk_audit_logs PRIMARY KEY (id)
);

CREATE TABLE modifier_groups (
    id uuid NOT NULL,
    name character varying(200) NOT NULL,
    min_select integer NOT NULL,
    max_select integer NOT NULL,
    is_active boolean NOT NULL,
    CONSTRAINT pk_modifier_groups PRIMARY KEY (id)
);

CREATE TABLE payment_methods (
    id uuid NOT NULL,
    name character varying(200) NOT NULL,
    kind integer NOT NULL,
    sort_order integer NOT NULL,
    is_active boolean NOT NULL,
    CONSTRAINT pk_payment_methods PRIMARY KEY (id)
);

CREATE TABLE price_lists (
    id uuid NOT NULL,
    name character varying(200) NOT NULL,
    is_default boolean NOT NULL,
    is_active boolean NOT NULL,
    CONSTRAINT pk_price_lists PRIMARY KEY (id)
);

CREATE TABLE printers (
    id uuid NOT NULL,
    name character varying(200) NOT NULL,
    connection integer NOT NULL,
    address character varying(200) NOT NULL,
    port integer NOT NULL,
    paper_width_mm integer NOT NULL,
    fallback_printer_id uuid,
    is_active boolean NOT NULL,
    CONSTRAINT pk_printers PRIMARY KEY (id),
    CONSTRAINT fk_printers_printers_fallback_printer_id FOREIGN KEY (fallback_printer_id) REFERENCES printers (id) ON DELETE SET NULL
);

CREATE TABLE roles (
    id uuid NOT NULL,
    name character varying(200) NOT NULL,
    CONSTRAINT pk_roles PRIMARY KEY (id)
);

CREATE TABLE settings (
    key character varying(100) NOT NULL,
    value character varying(4000) NOT NULL,
    CONSTRAINT pk_settings PRIMARY KEY (key)
);

CREATE TABLE stock_items (
    id uuid NOT NULL,
    name character varying(200) NOT NULL,
    unit integer NOT NULL,
    is_semi_finished boolean NOT NULL,
    average_unit_cost numeric(18,6) NOT NULL,
    current_quantity numeric(14,3) NOT NULL,
    critical_quantity numeric(14,3) NOT NULL,
    is_active boolean NOT NULL,
    CONSTRAINT pk_stock_items PRIMARY KEY (id)
);

CREATE TABLE areas (
    id uuid NOT NULL,
    name character varying(200) NOT NULL,
    sort_order integer NOT NULL,
    price_list_id uuid,
    is_active boolean NOT NULL,
    CONSTRAINT pk_areas PRIMARY KEY (id),
    CONSTRAINT fk_areas_price_lists_price_list_id FOREIGN KEY (price_list_id) REFERENCES price_lists (id) ON DELETE SET NULL
);

CREATE TABLE preparation_stations (
    id uuid NOT NULL,
    name character varying(200) NOT NULL,
    printer_id uuid,
    uses_kitchen_display boolean NOT NULL,
    is_active boolean NOT NULL,
    CONSTRAINT pk_preparation_stations PRIMARY KEY (id),
    CONSTRAINT fk_preparation_stations_printers_printer_id FOREIGN KEY (printer_id) REFERENCES printers (id) ON DELETE SET NULL
);

CREATE TABLE terminals (
    id uuid NOT NULL,
    name character varying(200) NOT NULL,
    type integer NOT NULL,
    receipt_printer_id uuid,
    last_seen_at timestamp with time zone,
    is_active boolean NOT NULL,
    CONSTRAINT pk_terminals PRIMARY KEY (id),
    CONSTRAINT fk_terminals_printers_receipt_printer_id FOREIGN KEY (receipt_printer_id) REFERENCES printers (id) ON DELETE SET NULL
);

CREATE TABLE role_permissions (
    role_id uuid NOT NULL,
    permission character varying(50) NOT NULL,
    CONSTRAINT pk_role_permissions PRIMARY KEY (role_id, permission),
    CONSTRAINT fk_role_permissions_roles_role_id FOREIGN KEY (role_id) REFERENCES roles (id) ON DELETE CASCADE
);

CREATE TABLE users (
    id uuid NOT NULL,
    full_name character varying(200) NOT NULL,
    username character varying(200) NOT NULL,
    password_hash character varying(500),
    pin_hash character varying(500) NOT NULL,
    role_id uuid NOT NULL,
    is_active boolean NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_users PRIMARY KEY (id),
    CONSTRAINT fk_users_roles_role_id FOREIGN KEY (role_id) REFERENCES roles (id) ON DELETE RESTRICT
);

CREATE TABLE modifiers (
    id uuid NOT NULL,
    group_id uuid NOT NULL,
    name character varying(200) NOT NULL,
    price_delta numeric(12,2) NOT NULL,
    sort_order integer NOT NULL,
    stock_item_id uuid,
    stock_quantity_delta numeric(14,3) NOT NULL,
    is_active boolean NOT NULL,
    CONSTRAINT pk_modifiers PRIMARY KEY (id),
    CONSTRAINT fk_modifiers_modifier_groups_group_id FOREIGN KEY (group_id) REFERENCES modifier_groups (id) ON DELETE CASCADE,
    CONSTRAINT fk_modifiers_stock_items_stock_item_id FOREIGN KEY (stock_item_id) REFERENCES stock_items (id) ON DELETE SET NULL
);

CREATE TABLE dining_tables (
    id uuid NOT NULL,
    area_id uuid NOT NULL,
    name character varying(200) NOT NULL,
    capacity integer NOT NULL,
    pos_x double precision NOT NULL,
    pos_y double precision NOT NULL,
    width double precision NOT NULL,
    height double precision NOT NULL,
    shape integer NOT NULL,
    is_active boolean NOT NULL,
    CONSTRAINT pk_dining_tables PRIMARY KEY (id),
    CONSTRAINT fk_dining_tables_areas_area_id FOREIGN KEY (area_id) REFERENCES areas (id) ON DELETE RESTRICT
);

CREATE TABLE categories (
    id uuid NOT NULL,
    parent_id uuid,
    name character varying(200) NOT NULL,
    color character varying(9),
    sort_order integer NOT NULL,
    preparation_station_id uuid,
    is_active boolean NOT NULL,
    CONSTRAINT pk_categories PRIMARY KEY (id),
    CONSTRAINT fk_categories_categories_parent_id FOREIGN KEY (parent_id) REFERENCES categories (id) ON DELETE RESTRICT,
    CONSTRAINT fk_categories_preparation_stations_preparation_station_id FOREIGN KEY (preparation_station_id) REFERENCES preparation_stations (id) ON DELETE SET NULL
);

CREATE TABLE business_days (
    id uuid NOT NULL,
    date date NOT NULL,
    status integer NOT NULL,
    opened_at timestamp with time zone NOT NULL,
    opened_by_id uuid NOT NULL,
    closed_at timestamp with time zone,
    closed_by_id uuid,
    last_check_no integer NOT NULL,
    CONSTRAINT pk_business_days PRIMARY KEY (id),
    CONSTRAINT fk_business_days_users_closed_by_id FOREIGN KEY (closed_by_id) REFERENCES users (id) ON DELETE RESTRICT,
    CONSTRAINT fk_business_days_users_opened_by_id FOREIGN KEY (opened_by_id) REFERENCES users (id) ON DELETE RESTRICT
);

CREATE TABLE stock_movements (
    id uuid NOT NULL,
    stock_item_id uuid NOT NULL,
    type integer NOT NULL,
    quantity numeric(14,3) NOT NULL,
    unit_cost numeric(18,6) NOT NULL,
    reason character varying(500),
    reference_id uuid,
    user_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_stock_movements PRIMARY KEY (id),
    CONSTRAINT fk_stock_movements_stock_items_stock_item_id FOREIGN KEY (stock_item_id) REFERENCES stock_items (id) ON DELETE RESTRICT,
    CONSTRAINT fk_stock_movements_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE RESTRICT
);

CREATE TABLE products (
    id uuid NOT NULL,
    category_id uuid NOT NULL,
    name character varying(200) NOT NULL,
    description character varying(1000),
    image_path character varying(500),
    preparation_station_id uuid,
    vat_rate numeric(7,2) NOT NULL,
    is_sold_out boolean NOT NULL,
    sort_order integer NOT NULL,
    is_active boolean NOT NULL,
    CONSTRAINT pk_products PRIMARY KEY (id),
    CONSTRAINT fk_products_categories_category_id FOREIGN KEY (category_id) REFERENCES categories (id) ON DELETE RESTRICT,
    CONSTRAINT fk_products_preparation_stations_preparation_station_id FOREIGN KEY (preparation_station_id) REFERENCES preparation_stations (id) ON DELETE SET NULL
);

CREATE TABLE cash_sessions (
    id uuid NOT NULL,
    business_day_id uuid NOT NULL,
    terminal_id uuid NOT NULL,
    user_id uuid NOT NULL,
    opening_amount numeric(12,2) NOT NULL,
    opened_at timestamp with time zone NOT NULL,
    closed_at timestamp with time zone,
    expected_cash numeric(12,2),
    counted_cash numeric(12,2),
    CONSTRAINT pk_cash_sessions PRIMARY KEY (id),
    CONSTRAINT fk_cash_sessions_business_days_business_day_id FOREIGN KEY (business_day_id) REFERENCES business_days (id) ON DELETE RESTRICT,
    CONSTRAINT fk_cash_sessions_terminals_terminal_id FOREIGN KEY (terminal_id) REFERENCES terminals (id) ON DELETE RESTRICT,
    CONSTRAINT fk_cash_sessions_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE RESTRICT
);

CREATE TABLE checks (
    id uuid NOT NULL,
    check_no integer NOT NULL,
    business_day_id uuid NOT NULL,
    order_type integer NOT NULL,
    table_id uuid,
    price_list_id uuid NOT NULL,
    status integer NOT NULL,
    guest_count integer NOT NULL,
    waiter_id uuid NOT NULL,
    note character varying(1000),
    opened_at timestamp with time zone NOT NULL,
    closed_at timestamp with time zone,
    closed_by_id uuid,
    bill_printed_at timestamp with time zone,
    subtotal numeric(12,2) NOT NULL,
    discount_total numeric(12,2) NOT NULL,
    service_charge_total numeric(12,2) NOT NULL,
    cover_charge_total numeric(12,2) NOT NULL,
    total numeric(12,2) NOT NULL,
    paid_total numeric(12,2) NOT NULL,
    CONSTRAINT pk_checks PRIMARY KEY (id),
    CONSTRAINT ck_checks_guest_count CHECK (guest_count > 0),
    CONSTRAINT ck_checks_table_for_dine_in CHECK (order_type <> 0 OR table_id IS NOT NULL),
    CONSTRAINT fk_checks_business_days_business_day_id FOREIGN KEY (business_day_id) REFERENCES business_days (id) ON DELETE RESTRICT,
    CONSTRAINT fk_checks_price_lists_price_list_id FOREIGN KEY (price_list_id) REFERENCES price_lists (id) ON DELETE RESTRICT,
    CONSTRAINT fk_checks_tables_table_id FOREIGN KEY (table_id) REFERENCES dining_tables (id) ON DELETE RESTRICT,
    CONSTRAINT fk_checks_users_closed_by_id FOREIGN KEY (closed_by_id) REFERENCES users (id) ON DELETE RESTRICT,
    CONSTRAINT fk_checks_users_waiter_id FOREIGN KEY (waiter_id) REFERENCES users (id) ON DELETE RESTRICT
);

CREATE TABLE product_modifier_groups (
    product_id uuid NOT NULL,
    modifier_group_id uuid NOT NULL,
    sort_order integer NOT NULL,
    CONSTRAINT pk_product_modifier_groups PRIMARY KEY (product_id, modifier_group_id),
    CONSTRAINT fk_product_modifier_groups_modifier_groups_modifier_group_id FOREIGN KEY (modifier_group_id) REFERENCES modifier_groups (id) ON DELETE CASCADE,
    CONSTRAINT fk_product_modifier_groups_products_product_id FOREIGN KEY (product_id) REFERENCES products (id) ON DELETE CASCADE
);

CREATE TABLE product_portions (
    id uuid NOT NULL,
    product_id uuid NOT NULL,
    name character varying(200) NOT NULL,
    recipe_multiplier numeric(14,3) NOT NULL,
    sort_order integer NOT NULL,
    is_active boolean NOT NULL,
    CONSTRAINT pk_product_portions PRIMARY KEY (id),
    CONSTRAINT fk_product_portions_products_product_id FOREIGN KEY (product_id) REFERENCES products (id) ON DELETE CASCADE
);

CREATE TABLE recipe_lines (
    id uuid NOT NULL,
    product_id uuid,
    semi_finished_item_id uuid,
    stock_item_id uuid NOT NULL,
    quantity numeric(14,3) NOT NULL,
    waste_percent numeric(7,2) NOT NULL,
    CONSTRAINT pk_recipe_lines PRIMARY KEY (id),
    CONSTRAINT ck_recipe_lines_quantity CHECK (quantity > 0),
    CONSTRAINT ck_recipe_lines_single_owner CHECK ((product_id IS NULL) <> (semi_finished_item_id IS NULL)),
    CONSTRAINT ck_recipe_lines_waste CHECK (waste_percent >= 0 AND waste_percent < 100),
    CONSTRAINT fk_recipe_lines_products_product_id FOREIGN KEY (product_id) REFERENCES products (id) ON DELETE CASCADE,
    CONSTRAINT fk_recipe_lines_stock_items_semi_finished_item_id FOREIGN KEY (semi_finished_item_id) REFERENCES stock_items (id) ON DELETE CASCADE,
    CONSTRAINT fk_recipe_lines_stock_items_stock_item_id FOREIGN KEY (stock_item_id) REFERENCES stock_items (id) ON DELETE RESTRICT
);

CREATE TABLE cash_movements (
    id uuid NOT NULL,
    cash_session_id uuid NOT NULL,
    type integer NOT NULL,
    amount numeric(12,2) NOT NULL,
    reason character varying(500) NOT NULL,
    user_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_cash_movements PRIMARY KEY (id),
    CONSTRAINT ck_cash_movements_amount CHECK (amount > 0),
    CONSTRAINT fk_cash_movements_cash_sessions_cash_session_id FOREIGN KEY (cash_session_id) REFERENCES cash_sessions (id) ON DELETE RESTRICT,
    CONSTRAINT fk_cash_movements_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE RESTRICT
);

CREATE TABLE check_discounts (
    id uuid NOT NULL,
    check_id uuid NOT NULL,
    type integer NOT NULL,
    value numeric(12,2) NOT NULL,
    amount numeric(12,2) NOT NULL,
    reason character varying(500),
    applied_by_id uuid NOT NULL,
    approved_by_id uuid,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_check_discounts PRIMARY KEY (id),
    CONSTRAINT fk_check_discounts_checks_check_id FOREIGN KEY (check_id) REFERENCES checks (id) ON DELETE CASCADE,
    CONSTRAINT fk_check_discounts_users_applied_by_id FOREIGN KEY (applied_by_id) REFERENCES users (id) ON DELETE RESTRICT,
    CONSTRAINT fk_check_discounts_users_approved_by_id FOREIGN KEY (approved_by_id) REFERENCES users (id) ON DELETE RESTRICT
);

CREATE TABLE kitchen_tickets (
    id uuid NOT NULL,
    check_id uuid NOT NULL,
    station_id uuid NOT NULL,
    type integer NOT NULL,
    created_by_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    print_status integer NOT NULL,
    print_attempts integer NOT NULL,
    printed_at timestamp with time zone,
    last_error character varying(1000),
    CONSTRAINT pk_kitchen_tickets PRIMARY KEY (id),
    CONSTRAINT fk_kitchen_tickets_checks_check_id FOREIGN KEY (check_id) REFERENCES checks (id) ON DELETE RESTRICT,
    CONSTRAINT fk_kitchen_tickets_preparation_stations_station_id FOREIGN KEY (station_id) REFERENCES preparation_stations (id) ON DELETE RESTRICT,
    CONSTRAINT fk_kitchen_tickets_users_created_by_id FOREIGN KEY (created_by_id) REFERENCES users (id) ON DELETE RESTRICT
);

CREATE TABLE payments (
    id uuid NOT NULL,
    check_id uuid NOT NULL,
    payment_method_id uuid NOT NULL,
    cash_session_id uuid NOT NULL,
    amount numeric(12,2) NOT NULL,
    received_amount numeric(12,2),
    change_amount numeric(12,2),
    status integer NOT NULL,
    user_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    voided_at timestamp with time zone,
    voided_by_id uuid,
    void_reason character varying(500),
    CONSTRAINT pk_payments PRIMARY KEY (id),
    CONSTRAINT ck_payments_amount CHECK (amount > 0),
    CONSTRAINT fk_payments_cash_sessions_cash_session_id FOREIGN KEY (cash_session_id) REFERENCES cash_sessions (id) ON DELETE RESTRICT,
    CONSTRAINT fk_payments_checks_check_id FOREIGN KEY (check_id) REFERENCES checks (id) ON DELETE RESTRICT,
    CONSTRAINT fk_payments_payment_methods_payment_method_id FOREIGN KEY (payment_method_id) REFERENCES payment_methods (id) ON DELETE RESTRICT,
    CONSTRAINT fk_payments_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE RESTRICT,
    CONSTRAINT fk_payments_users_voided_by_id FOREIGN KEY (voided_by_id) REFERENCES users (id) ON DELETE RESTRICT
);

CREATE TABLE check_items (
    id uuid NOT NULL,
    check_id uuid NOT NULL,
    product_id uuid NOT NULL,
    portion_id uuid NOT NULL,
    product_name character varying(200) NOT NULL,
    portion_name character varying(200) NOT NULL,
    quantity numeric(14,3) NOT NULL,
    unit_price numeric(12,2) NOT NULL,
    modifiers_total numeric(12,2) NOT NULL,
    line_total numeric(12,2) NOT NULL,
    vat_rate numeric(7,2) NOT NULL,
    note character varying(500),
    preparation_station_id uuid,
    status integer NOT NULL,
    waiter_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    sent_at timestamp with time zone,
    is_complimentary boolean NOT NULL,
    cancelled_at timestamp with time zone,
    cancelled_by_id uuid,
    reason character varying(500),
    approved_by_id uuid,
    transferred_from_check_id uuid,
    CONSTRAINT pk_check_items PRIMARY KEY (id),
    CONSTRAINT ck_check_items_quantity CHECK (quantity > 0),
    CONSTRAINT fk_check_items_checks_check_id FOREIGN KEY (check_id) REFERENCES checks (id) ON DELETE RESTRICT,
    CONSTRAINT fk_check_items_checks_transferred_from_check_id FOREIGN KEY (transferred_from_check_id) REFERENCES checks (id) ON DELETE RESTRICT,
    CONSTRAINT fk_check_items_preparation_stations_preparation_station_id FOREIGN KEY (preparation_station_id) REFERENCES preparation_stations (id) ON DELETE SET NULL,
    CONSTRAINT fk_check_items_product_portions_portion_id FOREIGN KEY (portion_id) REFERENCES product_portions (id) ON DELETE RESTRICT,
    CONSTRAINT fk_check_items_products_product_id FOREIGN KEY (product_id) REFERENCES products (id) ON DELETE RESTRICT,
    CONSTRAINT fk_check_items_users_approved_by_id FOREIGN KEY (approved_by_id) REFERENCES users (id) ON DELETE RESTRICT,
    CONSTRAINT fk_check_items_users_cancelled_by_id FOREIGN KEY (cancelled_by_id) REFERENCES users (id) ON DELETE RESTRICT,
    CONSTRAINT fk_check_items_users_waiter_id FOREIGN KEY (waiter_id) REFERENCES users (id) ON DELETE RESTRICT
);

CREATE TABLE product_prices (
    id uuid NOT NULL,
    portion_id uuid NOT NULL,
    price_list_id uuid NOT NULL,
    price numeric(12,2) NOT NULL,
    CONSTRAINT pk_product_prices PRIMARY KEY (id),
    CONSTRAINT ck_product_prices_price CHECK (price >= 0),
    CONSTRAINT fk_product_prices_price_lists_price_list_id FOREIGN KEY (price_list_id) REFERENCES price_lists (id) ON DELETE CASCADE,
    CONSTRAINT fk_product_prices_product_portions_portion_id FOREIGN KEY (portion_id) REFERENCES product_portions (id) ON DELETE CASCADE
);

CREATE TABLE check_item_modifiers (
    id uuid NOT NULL,
    check_item_id uuid NOT NULL,
    modifier_id uuid NOT NULL,
    name character varying(200) NOT NULL,
    price_delta numeric(12,2) NOT NULL,
    CONSTRAINT pk_check_item_modifiers PRIMARY KEY (id),
    CONSTRAINT fk_check_item_modifiers_check_items_check_item_id FOREIGN KEY (check_item_id) REFERENCES check_items (id) ON DELETE CASCADE,
    CONSTRAINT fk_check_item_modifiers_modifiers_modifier_id FOREIGN KEY (modifier_id) REFERENCES modifiers (id) ON DELETE RESTRICT
);

CREATE TABLE kitchen_ticket_lines (
    id uuid NOT NULL,
    ticket_id uuid NOT NULL,
    check_item_id uuid NOT NULL,
    quantity numeric(14,3) NOT NULL,
    text character varying(1000) NOT NULL,
    CONSTRAINT pk_kitchen_ticket_lines PRIMARY KEY (id),
    CONSTRAINT fk_kitchen_ticket_lines_check_items_check_item_id FOREIGN KEY (check_item_id) REFERENCES check_items (id) ON DELETE RESTRICT,
    CONSTRAINT fk_kitchen_ticket_lines_kitchen_tickets_ticket_id FOREIGN KEY (ticket_id) REFERENCES kitchen_tickets (id) ON DELETE CASCADE
);

CREATE TABLE payment_allocations (
    payment_id uuid NOT NULL,
    check_item_id uuid NOT NULL,
    quantity numeric(14,3) NOT NULL,
    CONSTRAINT pk_payment_allocations PRIMARY KEY (payment_id, check_item_id),
    CONSTRAINT fk_payment_allocations_check_items_check_item_id FOREIGN KEY (check_item_id) REFERENCES check_items (id) ON DELETE RESTRICT,
    CONSTRAINT fk_payment_allocations_payments_payment_id FOREIGN KEY (payment_id) REFERENCES payments (id) ON DELETE CASCADE
);

CREATE INDEX ix_areas_price_list_id ON areas (price_list_id);

CREATE INDEX ix_audit_logs_at ON audit_logs (at);

CREATE INDEX ix_audit_logs_entity_type_entity_id ON audit_logs (entity_type, entity_id);

CREATE INDEX ix_business_days_closed_by_id ON business_days (closed_by_id);

CREATE INDEX ix_business_days_opened_by_id ON business_days (opened_by_id);

CREATE UNIQUE INDEX ux_business_days_one_open ON business_days (status) WHERE status = 0;

CREATE INDEX ix_cash_movements_cash_session_id ON cash_movements (cash_session_id);

CREATE INDEX ix_cash_movements_user_id ON cash_movements (user_id);

CREATE INDEX ix_cash_sessions_business_day_id ON cash_sessions (business_day_id);

CREATE INDEX ix_cash_sessions_user_id ON cash_sessions (user_id);

CREATE UNIQUE INDEX ux_cash_sessions_one_open_per_terminal ON cash_sessions (terminal_id) WHERE closed_at IS NULL;

CREATE INDEX ix_categories_parent_id ON categories (parent_id);

CREATE INDEX ix_categories_preparation_station_id ON categories (preparation_station_id);

CREATE INDEX ix_check_discounts_applied_by_id ON check_discounts (applied_by_id);

CREATE INDEX ix_check_discounts_approved_by_id ON check_discounts (approved_by_id);

CREATE INDEX ix_check_discounts_check_id ON check_discounts (check_id);

CREATE INDEX ix_check_item_modifiers_check_item_id ON check_item_modifiers (check_item_id);

CREATE INDEX ix_check_item_modifiers_modifier_id ON check_item_modifiers (modifier_id);

CREATE INDEX ix_check_items_approved_by_id ON check_items (approved_by_id);

CREATE INDEX ix_check_items_cancelled_by_id ON check_items (cancelled_by_id);

CREATE INDEX ix_check_items_check_id ON check_items (check_id);

CREATE INDEX ix_check_items_portion_id ON check_items (portion_id);

CREATE INDEX ix_check_items_preparation_station_id ON check_items (preparation_station_id);

CREATE INDEX ix_check_items_product_id ON check_items (product_id);

CREATE INDEX ix_check_items_transferred_from_check_id ON check_items (transferred_from_check_id);

CREATE INDEX ix_check_items_waiter_id ON check_items (waiter_id);

CREATE UNIQUE INDEX ix_checks_business_day_id_check_no ON checks (business_day_id, check_no);

CREATE INDEX ix_checks_closed_by_id ON checks (closed_by_id);

CREATE INDEX ix_checks_price_list_id ON checks (price_list_id);

CREATE INDEX ix_checks_status ON checks (status);

CREATE INDEX ix_checks_waiter_id ON checks (waiter_id);

CREATE UNIQUE INDEX ux_checks_one_open_per_table ON checks (table_id) WHERE status = 0 AND table_id IS NOT NULL;

CREATE UNIQUE INDEX ix_dining_tables_area_id_name ON dining_tables (area_id, name);

CREATE INDEX ix_kitchen_ticket_lines_check_item_id ON kitchen_ticket_lines (check_item_id);

CREATE INDEX ix_kitchen_ticket_lines_ticket_id ON kitchen_ticket_lines (ticket_id);

CREATE INDEX ix_kitchen_tickets_check_id ON kitchen_tickets (check_id);

CREATE INDEX ix_kitchen_tickets_created_by_id ON kitchen_tickets (created_by_id);

CREATE INDEX ix_kitchen_tickets_print_status ON kitchen_tickets (print_status) WHERE print_status <> 1;

CREATE INDEX ix_kitchen_tickets_station_id ON kitchen_tickets (station_id);

CREATE INDEX ix_modifiers_group_id ON modifiers (group_id);

CREATE INDEX ix_modifiers_stock_item_id ON modifiers (stock_item_id);

CREATE INDEX ix_payment_allocations_check_item_id ON payment_allocations (check_item_id);

CREATE INDEX ix_payments_cash_session_id ON payments (cash_session_id);

CREATE INDEX ix_payments_check_id ON payments (check_id);

CREATE INDEX ix_payments_payment_method_id ON payments (payment_method_id);

CREATE INDEX ix_payments_user_id ON payments (user_id);

CREATE INDEX ix_payments_voided_by_id ON payments (voided_by_id);

CREATE INDEX ix_preparation_stations_printer_id ON preparation_stations (printer_id);

CREATE UNIQUE INDEX ix_price_lists_is_default ON price_lists (is_default) WHERE is_default;

CREATE INDEX ix_printers_fallback_printer_id ON printers (fallback_printer_id);

CREATE INDEX ix_product_modifier_groups_modifier_group_id ON product_modifier_groups (modifier_group_id);

CREATE INDEX ix_product_portions_product_id ON product_portions (product_id);

CREATE UNIQUE INDEX ix_product_prices_portion_id_price_list_id ON product_prices (portion_id, price_list_id);

CREATE INDEX ix_product_prices_price_list_id ON product_prices (price_list_id);

CREATE INDEX ix_products_category_id ON products (category_id);

CREATE INDEX ix_products_preparation_station_id ON products (preparation_station_id);

CREATE INDEX ix_recipe_lines_product_id ON recipe_lines (product_id);

CREATE INDEX ix_recipe_lines_semi_finished_item_id ON recipe_lines (semi_finished_item_id);

CREATE INDEX ix_recipe_lines_stock_item_id ON recipe_lines (stock_item_id);

CREATE UNIQUE INDEX ix_roles_name ON roles (name);

CREATE UNIQUE INDEX ix_stock_items_name ON stock_items (name);

CREATE INDEX ix_stock_movements_stock_item_id_created_at ON stock_movements (stock_item_id, created_at);

CREATE INDEX ix_stock_movements_user_id ON stock_movements (user_id);

CREATE INDEX ix_terminals_receipt_printer_id ON terminals (receipt_printer_id);

CREATE INDEX ix_users_role_id ON users (role_id);

CREATE UNIQUE INDEX ix_users_username ON users (username);

INSERT INTO __ef_migrations (migration_id, product_version)
VALUES ('20261202220149_InitialCreate', '10.0.15');

COMMIT;

START TRANSACTION;
DROP INDEX ix_users_username;

DROP INDEX ix_roles_name;

DROP INDEX ix_dining_tables_area_id_name;

ALTER TABLE users ADD deleted_at timestamp with time zone;

ALTER TABLE terminals ADD deleted_at timestamp with time zone;

ALTER TABLE stock_items ADD deleted_at timestamp with time zone;

ALTER TABLE roles ADD deleted_at timestamp with time zone;

ALTER TABLE products ADD deleted_at timestamp with time zone;

ALTER TABLE product_portions ADD deleted_at timestamp with time zone;

ALTER TABLE printers ADD deleted_at timestamp with time zone;

ALTER TABLE price_lists ADD deleted_at timestamp with time zone;

ALTER TABLE preparation_stations ADD deleted_at timestamp with time zone;

ALTER TABLE payment_methods ADD deleted_at timestamp with time zone;

ALTER TABLE modifiers ADD deleted_at timestamp with time zone;

ALTER TABLE modifier_groups ADD deleted_at timestamp with time zone;

ALTER TABLE dining_tables ADD deleted_at timestamp with time zone;

ALTER TABLE categories ADD deleted_at timestamp with time zone;

ALTER TABLE areas ADD deleted_at timestamp with time zone;

CREATE UNIQUE INDEX ix_users_username ON users (username) WHERE deleted_at IS NULL;

CREATE UNIQUE INDEX ix_roles_name ON roles (name) WHERE deleted_at IS NULL;

CREATE UNIQUE INDEX ix_dining_tables_area_id_name ON dining_tables (area_id, name) WHERE deleted_at IS NULL;

INSERT INTO __ef_migrations (migration_id, product_version)
VALUES ('20261202225305_SoftDelete', '10.0.15');

COMMIT;

START TRANSACTION;
ALTER TABLE checks ADD change_for numeric(12,2);

ALTER TABLE checks ADD courier_id uuid;

ALTER TABLE checks ADD customer_id uuid;

ALTER TABLE checks ADD customer_name character varying(200);

ALTER TABLE checks ADD customer_phone character varying(20);

ALTER TABLE checks ADD delivery_address character varying(1000);

ALTER TABLE checks ADD delivery_directions character varying(500);

ALTER TABLE checks ADD dispatched_at timestamp with time zone;

ALTER TABLE checks ADD planned_payment_method_id uuid;

CREATE TABLE customers (
    id uuid NOT NULL,
    name character varying(200) NOT NULL,
    phone character varying(20) NOT NULL,
    address character varying(1000),
    directions character varying(500),
    note character varying(500),
    order_count integer NOT NULL,
    last_order_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    deleted_at timestamp with time zone,
    CONSTRAINT pk_customers PRIMARY KEY (id)
);

CREATE INDEX ix_checks_courier_id ON checks (courier_id);

CREATE INDEX ix_checks_customer_id ON checks (customer_id);

CREATE INDEX ix_checks_planned_payment_method_id ON checks (planned_payment_method_id);

CREATE UNIQUE INDEX ix_customers_phone ON customers (phone) WHERE deleted_at IS NULL;

ALTER TABLE checks ADD CONSTRAINT fk_checks_customers_customer_id FOREIGN KEY (customer_id) REFERENCES customers (id) ON DELETE RESTRICT;

ALTER TABLE checks ADD CONSTRAINT fk_checks_payment_methods_planned_payment_method_id FOREIGN KEY (planned_payment_method_id) REFERENCES payment_methods (id) ON DELETE RESTRICT;

ALTER TABLE checks ADD CONSTRAINT fk_checks_users_courier_id FOREIGN KEY (courier_id) REFERENCES users (id) ON DELETE RESTRICT;

INSERT INTO __ef_migrations (migration_id, product_version)
VALUES ('20261202232316_DeliveryCustomers', '10.0.15');

COMMIT;

START TRANSACTION;
ALTER TABLE price_lists ADD active_days integer NOT NULL DEFAULT 0;

ALTER TABLE price_lists ADD active_from time without time zone;

ALTER TABLE price_lists ADD active_to time without time zone;

ALTER TABLE payments ADD tip_amount numeric(12,2) NOT NULL DEFAULT 0.0;

ALTER TABLE kitchen_tickets ADD ready_at timestamp with time zone;

ALTER TABLE kitchen_tickets ADD ready_by_id uuid;

ALTER TABLE customers ADD account_balance numeric(12,2) NOT NULL DEFAULT 0.0;

ALTER TABLE customers ADD consent_at timestamp with time zone;

ALTER TABLE customers ADD credit_limit numeric(12,2) NOT NULL DEFAULT 0.0;

ALTER TABLE customers ADD loyalty_points numeric(12,2) NOT NULL DEFAULT 0.0;

CREATE TABLE call_logs (
    id uuid NOT NULL,
    phone character varying(20),
    customer_id uuid,
    received_at timestamp with time zone NOT NULL,
    source character varying(100),
    line character varying(20),
    check_id uuid,
    handled_at timestamp with time zone,
    handled_by_id uuid,
    CONSTRAINT pk_call_logs PRIMARY KEY (id),
    CONSTRAINT fk_call_logs_checks_check_id FOREIGN KEY (check_id) REFERENCES checks (id) ON DELETE SET NULL,
    CONSTRAINT fk_call_logs_customers_customer_id FOREIGN KEY (customer_id) REFERENCES customers (id) ON DELETE SET NULL,
    CONSTRAINT fk_call_logs_users_handled_by_id FOREIGN KEY (handled_by_id) REFERENCES users (id) ON DELETE RESTRICT
);

CREATE TABLE customer_transactions (
    id uuid NOT NULL,
    customer_id uuid NOT NULL,
    ledger integer NOT NULL,
    type integer NOT NULL,
    amount numeric(12,2) NOT NULL,
    check_id uuid,
    payment_id uuid,
    cash_session_id uuid,
    payment_method_id uuid,
    note character varying(500),
    user_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_customer_transactions PRIMARY KEY (id),
    CONSTRAINT fk_customer_transactions_cash_sessions_cash_session_id FOREIGN KEY (cash_session_id) REFERENCES cash_sessions (id) ON DELETE RESTRICT,
    CONSTRAINT fk_customer_transactions_checks_check_id FOREIGN KEY (check_id) REFERENCES checks (id) ON DELETE RESTRICT,
    CONSTRAINT fk_customer_transactions_customers_customer_id FOREIGN KEY (customer_id) REFERENCES customers (id) ON DELETE RESTRICT,
    CONSTRAINT fk_customer_transactions_payment_methods_payment_method_id FOREIGN KEY (payment_method_id) REFERENCES payment_methods (id) ON DELETE RESTRICT,
    CONSTRAINT fk_customer_transactions_payments_payment_id FOREIGN KEY (payment_id) REFERENCES payments (id) ON DELETE RESTRICT,
    CONSTRAINT fk_customer_transactions_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE RESTRICT
);

CREATE TABLE reservations (
    id uuid NOT NULL,
    customer_name character varying(200) NOT NULL,
    phone character varying(20),
    customer_id uuid,
    guest_count integer NOT NULL,
    at timestamp with time zone NOT NULL,
    duration_minutes integer NOT NULL,
    table_id uuid,
    note character varying(500),
    status integer NOT NULL,
    created_by_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone,
    CONSTRAINT pk_reservations PRIMARY KEY (id),
    CONSTRAINT ck_reservations_duration CHECK (duration_minutes > 0),
    CONSTRAINT ck_reservations_guest_count CHECK (guest_count > 0),
    CONSTRAINT fk_reservations_customers_customer_id FOREIGN KEY (customer_id) REFERENCES customers (id) ON DELETE SET NULL,
    CONSTRAINT fk_reservations_tables_table_id FOREIGN KEY (table_id) REFERENCES dining_tables (id) ON DELETE SET NULL,
    CONSTRAINT fk_reservations_users_created_by_id FOREIGN KEY (created_by_id) REFERENCES users (id) ON DELETE RESTRICT
);

CREATE TABLE staff_shifts (
    id uuid NOT NULL,
    user_id uuid NOT NULL,
    started_at timestamp with time zone NOT NULL,
    ended_at timestamp with time zone,
    terminal_id uuid,
    CONSTRAINT pk_staff_shifts PRIMARY KEY (id),
    CONSTRAINT fk_staff_shifts_terminals_terminal_id FOREIGN KEY (terminal_id) REFERENCES terminals (id) ON DELETE SET NULL,
    CONSTRAINT fk_staff_shifts_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE RESTRICT
);

ALTER TABLE payments ADD CONSTRAINT ck_payments_tip CHECK (tip_amount >= 0);

CREATE INDEX ix_kitchen_tickets_ready_by_id ON kitchen_tickets (ready_by_id);

CREATE INDEX ix_kitchen_tickets_waiting ON kitchen_tickets (created_at) WHERE ready_at IS NULL;

CREATE INDEX ix_call_logs_check_id ON call_logs (check_id);

CREATE INDEX ix_call_logs_customer_id ON call_logs (customer_id);

CREATE INDEX ix_call_logs_handled_by_id ON call_logs (handled_by_id);

CREATE INDEX ix_call_logs_received_at ON call_logs (received_at);

CREATE INDEX ix_customer_transactions_cash_session_id ON customer_transactions (cash_session_id);

CREATE INDEX ix_customer_transactions_check_id ON customer_transactions (check_id);

CREATE INDEX ix_customer_transactions_customer_id_created_at ON customer_transactions (customer_id, created_at);

CREATE INDEX ix_customer_transactions_payment_id ON customer_transactions (payment_id);

CREATE INDEX ix_customer_transactions_payment_method_id ON customer_transactions (payment_method_id);

CREATE INDEX ix_customer_transactions_user_id ON customer_transactions (user_id);

CREATE INDEX ix_reservations_at ON reservations (at);

CREATE INDEX ix_reservations_created_by_id ON reservations (created_by_id);

CREATE INDEX ix_reservations_customer_id ON reservations (customer_id);

CREATE INDEX ix_reservations_table_id ON reservations (table_id);

CREATE INDEX ix_staff_shifts_started_at ON staff_shifts (started_at);

CREATE INDEX ix_staff_shifts_terminal_id ON staff_shifts (terminal_id);

CREATE UNIQUE INDEX ux_staff_shifts_one_open_per_user ON staff_shifts (user_id) WHERE ended_at IS NULL;

ALTER TABLE kitchen_tickets ADD CONSTRAINT fk_kitchen_tickets_users_ready_by_id FOREIGN KEY (ready_by_id) REFERENCES users (id) ON DELETE RESTRICT;

INSERT INTO role_permissions (role_id, permission)
SELECT role_id, 'ManageCustomerAccounts' FROM role_permissions WHERE permission = 'ManageSettings'
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission)
SELECT DISTINCT role_id, 'ManageReservations' FROM role_permissions WHERE permission IN ('ManageSettings', 'TakePayment')
ON CONFLICT DO NOTHING;

INSERT INTO payment_methods (id, name, kind, sort_order, is_active)
SELECT gen_random_uuid(), 'Veresiye (Cari)', 4, 20, TRUE WHERE NOT EXISTS (SELECT 1 FROM payment_methods WHERE kind = 4);
INSERT INTO payment_methods (id, name, kind, sort_order, is_active)
SELECT gen_random_uuid(), 'Puan', 5, 21, TRUE WHERE NOT EXISTS (SELECT 1 FROM payment_methods WHERE kind = 5);

INSERT INTO __ef_migrations (migration_id, product_version)
VALUES ('20261203230311_Asama12', '10.0.15');

COMMIT;

START TRANSACTION;
DROP INDEX ix_stock_items_name;

ALTER TABLE stock_items ALTER COLUMN name TYPE character varying(100);

ALTER TABLE stock_items ADD recipe_yield numeric(14,3) NOT NULL DEFAULT 1.0;

ALTER TABLE modifiers ADD linked_product_id uuid;

ALTER TABLE check_items ADD source_item_id uuid;

CREATE TABLE combo_components (
    id uuid NOT NULL,
    combo_product_id uuid NOT NULL,
    product_id uuid NOT NULL,
    portion_id uuid NOT NULL,
    quantity numeric(14,3) NOT NULL,
    sort_order integer NOT NULL,
    CONSTRAINT pk_combo_components PRIMARY KEY (id),
    CONSTRAINT ck_combo_components_not_self CHECK (combo_product_id <> product_id),
    CONSTRAINT ck_combo_components_quantity CHECK (quantity > 0),
    CONSTRAINT fk_combo_components_product_portions_portion_id FOREIGN KEY (portion_id) REFERENCES product_portions (id) ON DELETE RESTRICT,
    CONSTRAINT fk_combo_components_products_combo_product_id FOREIGN KEY (combo_product_id) REFERENCES products (id) ON DELETE CASCADE,
    CONSTRAINT fk_combo_components_products_product_id FOREIGN KEY (product_id) REFERENCES products (id) ON DELETE RESTRICT
);

CREATE UNIQUE INDEX ix_stock_items_name ON stock_items (name) WHERE deleted_at IS NULL;

CREATE INDEX ix_modifiers_linked_product_id ON modifiers (linked_product_id);

CREATE INDEX ix_combo_components_combo_product_id ON combo_components (combo_product_id);

CREATE INDEX ix_combo_components_portion_id ON combo_components (portion_id);

CREATE INDEX ix_combo_components_product_id ON combo_components (product_id);

ALTER TABLE modifiers ADD CONSTRAINT fk_modifiers_products_linked_product_id FOREIGN KEY (linked_product_id) REFERENCES products (id) ON DELETE SET NULL;

INSERT INTO __ef_migrations (migration_id, product_version)
VALUES ('20261205210052_Asama13', '10.0.15');

COMMIT;

START TRANSACTION;
ALTER TABLE terminals ADD approved_at timestamp with time zone;

ALTER TABLE terminals ADD key_hash character varying(64);

CREATE UNIQUE INDEX ix_terminals_key_hash ON terminals (key_hash) WHERE key_hash IS NOT NULL;

UPDATE terminals SET approved_at = now() WHERE deleted_at IS NULL;

UPDATE audit_logs SET details_json = jsonb_set(details_json, '{CallerId.Key}', '"gizlendi"'::jsonb)
WHERE action = 'Settings.Saved' AND jsonb_typeof(details_json) = 'object'
  AND details_json ? 'CallerId.Key' AND coalesce(details_json->>'CallerId.Key', '') <> '';

INSERT INTO __ef_migrations (migration_id, product_version)
VALUES ('20261206133448_Asama14', '10.0.15');

COMMIT;

